using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using Whisper.net;

namespace DesktopAgent.Services
{
    public class SpeechService
    {
        public event EventHandler<string>? OnSpeechRecognized;
        private WhisperProcessor? _processor;
        private WaveInEvent? _waveIn;
        private MemoryStream? _audioBuffer;
        private bool _isListening = false;

        public void StartListening()
        {
            if (_isListening) return;
            _isListening = true;

            Task.Run(async () =>
            {
                try
                {
                    string modelPath = @"C:\Users\Twlz\Desktop\Desktop-Agent-main\src\DesktopAgent\bin\Release\net10.0-windows10.0.19041.0\ggml-base.bin";

                    if (!File.Exists(modelPath))
                    {
                        OnSpeechRecognized?.Invoke(this, "오류: 지정된 경로에서 모델 파일을 찾을 수 없습니다.");
                        return;
                    }

                    using var whisperFactory = WhisperFactory.FromPath(modelPath);
                    var builder = whisperFactory.CreateBuilder().WithLanguage("ko");
                    _processor = builder.Build();

                    OnSpeechRecognized?.Invoke(this, "마이크 음성 인식 중...");

                    _waveIn = new WaveInEvent
                    {
                        WaveFormat = new WaveFormat(16000, 16, 1),
                        BufferMilliseconds = 500
                    };

                    _audioBuffer = new MemoryStream();

                    _waveIn.DataAvailable += (s, e) =>
                    {
                        try
                        {
                            lock (_audioBuffer)
                            {
                                _audioBuffer.Write(e.Buffer, 0, e.BytesRecorded);
                            }
                        }
                        catch { }
                    };

                    _waveIn.StartRecording();

                    while (_isListening)
                    {
                        // 문장이 잘리는 현상을 완화하기 위해 처리 주기를 3초로 여유 있게 조정
                        await Task.Delay(3000);

                        byte[]? rawPcmData = null;
                        lock (_audioBuffer)
                        {
                            // 최소 버퍼 누적 크기를 높여 짧은 잡음이 팝송 가사 등의 환각으로 튀는 것 방지
                            if (_audioBuffer.Length > 8192)
                            {
                                rawPcmData = _audioBuffer.ToArray();
                                _audioBuffer.SetLength(0);
                            }
                        }

                        if (rawPcmData != null && rawPcmData.Length > 0 && _processor != null)
                        {
                            if (IsTooQuiet(rawPcmData)) continue;

                            using var memoryStream = new MemoryStream();
                            using (var writer = new BinaryWriter(memoryStream, System.Text.Encoding.UTF8, true))
                            {
                                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                                writer.Write(36 + rawPcmData.Length);
                                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
                                writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
                                writer.Write(16);
                                writer.Write((short)1);
                                writer.Write((short)1);
                                writer.Write(16000);
                                writer.Write(32000);
                                writer.Write((short)2);
                                writer.Write((short)16);
                                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                                writer.Write(rawPcmData.Length);
                                writer.Write(rawPcmData);
                            }

                            memoryStream.Position = 0;

                            await foreach (var data in _processor.ProcessAsync(memoryStream))
                            {
                                string text = data.Text.Trim();

                                if (string.IsNullOrWhiteSpace(text)) continue;
                                if (IsHallucination(text)) continue;

                                OnSpeechRecognized?.Invoke(this, text);
                            }
                        }
                    }

                    _waveIn.StopRecording();
                }
                catch (Exception ex)
                {
                    OnSpeechRecognized?.Invoke(this, $"음성 인식 오류: {ex.Message}");
                }
            });
        }

        private bool IsTooQuiet(byte[] pcmData)
        {
            long sum = 0;
            int sampleCount = pcmData.Length / 2;

            for (int i = 0; i < pcmData.Length; i += 2)
            {
                short sample = BitConverter.ToInt16(pcmData, i);
                sum += sample * sample;
            }

            double rms = Math.Sqrt((double)sum / sampleCount);
            return rms < 400.0;
        }

        private bool IsHallucination(string text)
        {
            // 1. 깨진 유니코드 문자가 들어있는 경우 차단
            if (text.Contains('\ufffd')) return true;

            // 2. 키릴 문자, 그리스어, 히브리어, 한자 등 제3의 외국어 문자가 섞인 경우 무조건 차단
            if (Regex.IsMatch(text, @"[\p{IsCyrillic}\p{IsGreek}\p{IsHebrew}\p{IsCJKUnifiedIdeographs}]")) return true;

            // 3. 한글과 영어가 한 문장 안에 같이 존재하는 경우 차단
            if (Regex.IsMatch(text, "[가-힣]") && Regex.IsMatch(text, "[a-zA-Z]")) return true;

            // 4. 대괄호[]나 소괄호()로 감싸진 전형적인 시스템/메타데이터 텍스트 차단
            if (Regex.IsMatch(text, @"^[\(\[\{].*[\)\]\}]$")) return true;

            // 5. 한글이 없으면서 1~2단어로만 된 의미 없는 단발성 영단어 차단 (단, 물음표가 포함된 영어 문장 등은 허용)
            if (!Regex.IsMatch(text, "[가-힣]") && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2 && !text.Contains("?")) return true;

            // 6. 알려진 환각 단어 및 특수 기호 차단
            string lowerText = text.ToLower();
            if (lowerText.Contains("hinter") || lowerText.Contains("started") || lowerText.Contains("matterife") || lowerText.Contains("bort") || lowerText.Contains("piranha") || lowerText.Contains("istiyorum")) return true;
            if (text == "." || text == "..." || text == "-" || text == "♪" || text == "---" || text == "(" || text == ")") return true;

            return false;
        }

        public void StopListening()
        {
            _isListening = false;
            try
            {
                _waveIn?.StopRecording();
                _waveIn?.Dispose();
                _waveIn = null;
                _audioBuffer?.Dispose();
                _audioBuffer = null;
                _processor?.Dispose();
                _processor = null;
            }
            catch { }
        }
    }
}