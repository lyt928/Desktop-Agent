using System.Text;
using System.Text.Json;
using DesktopAgent.Features.ResourceMonitoring;
using DesktopAgent.ResourceAnalysis;

Console.OutputEncoding = Encoding.UTF8;
return AnalysisCommand.Run(args, Console.Out, Console.Error);

namespace DesktopAgent.ResourceAnalysis
{
    internal static class AnalysisCommand
    {
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            if (args.Length > 0 && args[0] == "--cpu-audit")
                return CpuTrainingCommand.Audit(args, output, error);
            if (args.Length > 0 && args[0] == "--cpu-train")
                return CpuTrainingCommand.Train(args, output, error);
            if (args.Length > 0 && args[0] == "--cpu-install")
                return CpuTrainingCommand.Install(args, output, error);
            if (args.Length > 0 && args[0] == "--install-change")
                return InstallModel(args, output, error);
            string database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DesktopAgent", "resource-monitor.db");
            string directory = Path.Combine(Path.GetTempPath(), "DesktopAgent", "ResourceAnalysis",
                DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(9)).ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
            string? preparedDirectory = null;
            string? comparisonDirectory = null;
            string? futureDatabase = null;
            bool databaseSpecified = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "--help" or "-h")
                {
                    output.WriteLine("사용법: DesktopAgent.ResourceAnalysis [--database 수집DB] [--output 새결과폴더]");
                    output.WriteLine("학습: DesktopAgent.ResourceAnalysis --train 준비자료폴더 [--output 새실험폴더]");
                    output.WriteLine("변화량 비교: --compare-change 준비자료폴더 [--future-database 새기간평가DB] [--output 새결과폴더]");
                    output.WriteLine("앱 AI 모델 설치/사용 켜기: --install-change change-model.zip [--model-root 로컬모델폴더]");
                    output.WriteLine("기본 DB: %LOCALAPPDATA%/DesktopAgent/resource-monitor.db (읽기 전용)");
                    output.WriteLine("기본 결과: %TEMP%/DesktopAgent/ResourceAnalysis/날짜-고유번호");
                    output.WriteLine("CPU 학습: --cpu-train [수집DB] [새결과폴더] / 확인: --cpu-audit [수집DB]");
                    output.WriteLine("CPU 모델 설치(개발자): --cpu-install cpu-model.zip");
                    return 0;
                }
                if (args[i] is not ("--database" or "--output" or "--train" or "--compare-change" or "--future-database") || i + 1 >= args.Length ||
                    args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine("인자를 확인하세요. --help로 사용법을 볼 수 있습니다.");
                    return 2;
                }
                string option = args[i];
                string value = args[++i];
                if (string.IsNullOrWhiteSpace(value)) { error.WriteLine("빈 경로를 사용할 수 없습니다."); return 2; }
                if (option == "--database") { database = value; databaseSpecified = true; }
                else if (option == "--train") preparedDirectory = value;
                else if (option == "--compare-change") comparisonDirectory = value;
                else if (option == "--future-database") futureDatabase = value;
                else directory = value;
            }
            if ((preparedDirectory is not null && (databaseSpecified || comparisonDirectory is not null)) ||
                (comparisonDirectory is not null && databaseSpecified) ||
                (futureDatabase is not null && comparisonDirectory is null))
            {
                error.WriteLine("분석/학습/변화량 비교는 함께 지정할 수 없습니다. --future-database는 --compare-change에서만 사용합니다.");
                return 2;
            }
            try
            {
                database = Path.GetFullPath(database);
                directory = Path.GetFullPath(directory);
                if (Directory.Exists(directory) || File.Exists(directory))
                    throw new IOException("결과 폴더가 이미 있습니다. 새 경로를 지정하세요.");
                if (comparisonDirectory is not null)
                {
                    PreparedTrainingData data = PreparedDataset.ReadTraining(comparisonDirectory);
                    ChronologicalResult comparison = ChronologicalExperiment.Run(data, directory, futureDatabase, output);
                    output.WriteLine($"변화량 비교 완료. 새 기간 상태: {comparison.Future.Status}, 후보 {comparison.Future.EligibleRows:N0}행");
                    output.WriteLine($"보고서: {Path.Combine(directory, "report.md")}");
                    output.WriteLine("두 모델 저장·재로드 완료. 앱 적용은 후속입니다.");
                    return 0;
                }
                if (preparedDirectory is not null)
                {
                    PreparedData data = PreparedDataset.Read(preparedDirectory);
                    output.WriteLine($"FastTree 고정 설정 학습: {data.Train.Length:N0}행 / 보관한 평가 자료 {data.Test.Length:N0}행");
                    ExperimentResult experiment = FastTreeExperiment.Run(data, directory);
                    output.WriteLine($"학습·저장·재로드 완료. 평가 MAE {experiment.ModelScore.Regression.MaeGiB:F4}GiB / RMSE {experiment.ModelScore.Regression.RmseGiB:F4}GiB");
                    output.WriteLine($"보고서: {Path.Combine(directory, "report.md")}");
                    output.WriteLine($"모델: {Path.Combine(directory, "model.zip")}");
                    output.WriteLine("첫 실험 결과입니다. 앱 예측기·알림 자동 적용은 후속입니다.");
                    return 0;
                }
                AnalysisResult result = MemoryDataset.Build(SampleReader.Read(database));
                ReportWriter.Write(result, directory);
                AnalysisSummary s = result.Summary;
                output.WriteLine($"분석 완료: 원본 {s.Audit.RawRows:N0}행 / 유효 {s.Audit.ValidSamples:N0}행");
                output.WriteLine($"학습 자료 {s.DatasetRows:N0}행: 학습 {s.TrainRows:N0} / 평가 {s.TestRows:N0} / 경계 제외 {s.PurgedRows:N0}");
                output.WriteLine($"보고서: {Path.Combine(directory, "report.md")}");
                output.WriteLine("원본 DB 읽기 전용. AI 모델 학습·앱 적용은 후속입니다.");
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                ArgumentException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or
                JsonException or KeyNotFoundException or InvalidDataException)
            {
                error.WriteLine($"분석 실패: {exception.Message}");
                return 1;
            }
        }

        private static int InstallModel(string[] args, TextWriter output, TextWriter error)
        {
            if (args.Length is not (2 or 4) || (args.Length == 4 && args[2] != "--model-root") ||
                string.IsNullOrWhiteSpace(args[1]) || (args.Length == 4 && string.IsNullOrWhiteSpace(args[3])))
            {
                error.WriteLine("사용법: --install-change change-model.zip [--model-root 로컬모델폴더]");
                return 2;
            }
            try
            {
                var store = new MemoryAiModelStore(args.Length == 4 ? args[3] : null);
                MemoryAiSettings installed = store.ImportAsync(args[1]).GetAwaiter().GetResult();
                // Confirm the committed pointer can be read and its installed model initialized.
                using MemoryAiPredictor model = store.Load(store.ReadSettings());
                output.WriteLine("AI 변화량 모델 설치·입출력 계약 확인 완료. AI 예측(실험) 사용 설정을 켰습니다.");
                output.WriteLine("모델 SHA-256: " + installed.ModelSha256);
                output.WriteLine("설정: " + store.SettingsPath);
                output.WriteLine("수집 켬/끔 설정은 유지됩니다. 새 빌드의 앱을 실행하면 적용됩니다.");
                return 0;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                error.WriteLine("AI 모델 설치 실패: " + exception.Message);
                return 1;
            }
        }
    }
}
