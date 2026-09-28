/* Derived from the approved CharacterWindow.xaml geometry; editable vector parts.
   Not a raster segmentation model. Palette and the resting silhouette are retained.
   Front/back feet separated; a connecting neck patch and one holding-wing pose added. */
(function (scope) {
  const ink = '#343D46';
  const shape = (points, fill, stroke = null) => ({points, fill, stroke});
  const parts = {
    backFoot: [shape([[60,81],[66,81],[66,87],[75,87],[75,89],[63,89],[63,83],[60,83]],'#DB7931',ink)],
    frontFoot: [shape([[43,81],[51,81],[51,88],[40,88],[40,90],[53,90],[53,81]],'#DB7931',ink)],
    body: [
      shape([[27,55],[37,55],[37,51],[49,51],[49,53],[68,53],[68,57],[78,57],[78,53],[84,53],[84,69],[81,69],[81,77],[72,77],[72,83],[39,83],[39,80],[31,80],[31,75],[26,75]],'#F3F1EB',ink),
      shape([[46,76],[75,76],[75,79],[68,79],[68,82],[42,82],[42,79],[35,79],[35,75]],'#DAD7D1')],
    neck: [shape([[43,50],[63,50],[63,68],[43,68]],'#F3F1EB')],
    head: [
      shape([[40,20],[60,20],[60,23],[66,23],[66,27],[70,27],[70,49],[67,49],[67,57],[63,57],[63,63],[45,63],[45,59],[38,59],[38,54],[35,54],[35,27],[39,27]],'#F8F7F2',ink),
      shape([[44,56],[65,56],[65,60],[61,60],[61,63],[46,63],[46,60],[41,60],[41,55]],'#E6E2DC'),
      shape([[35,42],[20,42],[20,45],[15,45],[15,52],[21,52],[21,55],[35,55],[35,51],[40,51],[40,46],[35,46]],'#F0A34E',ink),
      shape([[20,51],[35,51],[35,49],[40,49],[40,51],[35,51],[35,54],[21,54]],'#E58335')],
    eye: [shape([[55,37],[59,37],[59,41],[55,41]],'#272D34')],
    wing: [shape([[60,64],[75,64],[75,67],[79,67],[79,73],[70,73],[70,76],[57,76],[57,72],[60,72]],'#E7E4DE')],
    holdingWing: [shape([[61,64],[71,64],[71,71],[61,71],[61,74],[48,74],[48,70],[55,70],[55,67],[61,67]],'#E7E4DE',ink)]
  };
  // No movement tracks here: changing these values retargets the shared clips.
  const packs = {
    duck: {label:'원래 오리',bodyScale:[1,1],headScale:[1,1],feetSpread:0,grip:[51,72]},
    round: {label:'큰 머리 · 짧은 몸',bodyScale:[1.10,.82],headScale:[1.16,1.08],feetSpread:3,grip:[49,70]}
  };
  const props = {
    none: null,
    box: {label:'상자',anchor:[11,17],shapes:[
      shape([[0,2],[20,2],[20,20],[0,20]],'#CC995F',ink),
      shape([[0,2],[6,0],[23,0],[20,2]],'#E0B67B',ink),
      shape([[9,2],[12,2],[12,20],[9,20]],'#F0D5A6'),
      shape([[3,6],[7,6],[7,8],[3,8]],ink)]},
    memo: {label:'메모',anchor:[9,15],shapes:[
      shape([[0,0],[17,0],[17,18],[0,18]],'#F5E4A9',ink),
      shape([[4,5],[13,5],[13,7],[4,7]],'#7C745D'),
      shape([[4,10],[10,10],[10,12],[4,12]],'#7C745D')]}
  };
  const data = {parts,packs,props};
  if (typeof module !== 'undefined') module.exports = data;
  else scope.T21Assets = data;
})(globalThis);
