// A small isometric power plant. Orthographic projection in logical tile units.
import fs from 'node:fs';
let pieces=[];
const point=(x,y,z)=>[241+15*(x-y),54+7.5*(x+y)-14*z].map(n=>Number(n.toFixed(2)));
const points=p=>p.map(q=>point(...q).join(',')).join(' ');
function shape(p,c,outline='none',w=.5){
  pieces.push(`<polygon points="${points(p)}" fill="${c}" stroke="${outline}" stroke-width="${w}" stroke-linejoin="round"/>`);
}
function line(p,c,w=1){
  pieces.push(`<polyline points="${points(p)}" fill="none" stroke="${c}" stroke-width="${w}" stroke-linejoin="round" stroke-linecap="round"/>`);
}
const stone=['#d6dedc','#99a9a8','#718282'], mist=['#e5ecea','#c4d0cf','#8fa09f'],
   slate=['#839491','#4f6261','#344544'], shadow=['#455555','#273938','#202d2d'],
   steel=['#afc1bf','#809493','#506768'], jade=['#9cd3b5','#58a381','#377b68'],
   pine=['#73a68b','#518268','#336558'], copper=['#f9c28a','#d78d51','#ad5a33'],
   orange=['#ffd37c','#f9ad4f','#df8131'], chalk=['#fdf6de','#e8dfc5','#baad91'];
function box(x,y,z,l,d,h,material,outline='none',w=.5){
 const [t,a,b]=material,X=x+l,Y=y+d,Z=z+h;
 shape([[x,Y,z],[X,Y,z],[X,Y,Z],[x,Y,Z]],a,outline,w);
 shape([[X,y,z],[X,Y,z],[X,Y,Z],[X,y,Z]],b,outline,w);
 shape([[x,y,Z],[X,y,Z],[X,Y,Z],[x,Y,Z]],t,outline,w);
}
function roof(x,y,z,l,d,c) {shape([[x,y,z],[x+l,y,z],[x+l,y+d,z],[x,y+d,z]],c)}
function ellipse(x,y,z,r,c,s='none',w=.8){
 let [a,b]=point(x,y,z);
 pieces.push(`<ellipse cx="${a}" cy="${b}" rx="${r*15}" ry="${r*7.5}" fill="${c}" stroke="${s}" stroke-width="${w}"/>`);
}
function face(x,y,z,w,h,c,right=false){
 const dx=right?0:w,dy=right?w:0;
 shape([[x,y,z],[x+dx,y+dy,z],[x+dx,y+dy,z+h],[x,y,z+h]],c);
}
function fan(x,y,z,r=1){
 ellipse(x,y,z,r,'#344846','#e7efe9',1);
 for(let i=0;i<8;i++){
   const angle=i*Math.PI/4;
   let p=(a,d)=>[x+r*.7*d*Math.cos(a),y+r*.7*d*Math.sin(a),z];
   shape([p(angle,.16),p(angle,.96),p(angle+.48,.87),p(angle+.77,.19)],'#859d99');
 }
 ellipse(x,y,z,.17*r,'#b9d0c9');
}
function strip(x,y,z,w,d,h,material){
 box(x,y,z,w,d,h,material);
}
function duct(pts,width=7){
 line(pts,'#874529',width+1.8);
 line(pts,'#e79858',width);
 line(pts.map(([x,y,z])=>[x,y,z+width*.019]),'#ffd199',1.4);
}
function tower(x,y,z,height){
 box(x-.15,y-.15,z,1.56,1.56,.25,slate);
 box(x,y,z+.25,1.26,1.26,height-.25,mist);
 for(let i=.34;i<height-.05;i+=.82)box(x-.025,y-.025,z+i,1.31,1.31,.38,copper);
 box(x-.08,y-.08,z+height-.14,1.42,1.42,.24,slate);
 roof(x+.18,y+.18,z+height+.103,.9,.9,'#253734');
}
function tree(x,y,k){
 box(x+.25*k,y+.25*k,0,.28*k,.28*k,1*k,['#d8a673','#99603a','#6e492d']);
 box(x-.1*k,y-.1*k,.55*k,1*k,1*k,.65*k,pine);
 box(x+.04*k,y+.04*k,1.18*k,.72*k,.72*k,.62*k,jade);
 box(x+.22*k,y+.22*k,1.78*k,.36*k,.36*k,.37*k,pine);
}
function cargo(x,y,size=1,z=0){
 box(x,y,z,size,size,size,copper);
 for(const o of [.12,.78]){
  face(x+o*size,y+size,z,.1*size,size,'#955432');
  face(x+size,y+o*size,z,.1*size,size,'#844526',true);
  roof(x+o*size,y,z+size,.1*size,size,'#ce8753');
 }
}
pieces.push(`<svg viewBox="0 0 460 225" class="factory" xmlns="http://www.w3.org/2000/svg" aria-hidden="true"><defs>
<linearGradient id="terrain" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#eef4f1"/><stop offset="1" stop-color="#94b8a7"/></linearGradient>
<filter id="blur" x="-30%" y="-60%" width="160%" height="240%"><feGaussianBlur stdDeviation="9"/></filter>
<pattern id="tileDots" width="12" height="12" patternUnits="userSpaceOnUse"><circle fill="currentColor" cx="6" cy="6" r=".75"/></pattern>
</defs><rect width="460" height="225" fill="url(#tileDots)" opacity=".14"/>
<g fill="none" stroke="currentColor" stroke-dasharray="3 4" stroke-width=".8" opacity=".34"><path d="M17 146l128 -64m-77 92 86-43m206 3 115-58M270 182l88 44M81 44l120 60M342 105l104 52M123 192l34-17M379 66l51-26"/><path d="M140 56v-22m235 116v27M95 130v23"/></g>
<path d="M24 124h6m-3 -3v6m78 42h7m-3.5 -3.5v7M56 69h6m-3 -3v6M193 28h7m-3.5 -3.5v7M410 172h6m-3 -3v6m-43 -139h6m-3 -3v6" stroke="currentColor" stroke-width="1" opacity=".45"/>
<path d="M96 137L235 66 405 145 268 216Z" fill="#203931" opacity=".21" filter="url(#blur)"/>`);
pieces.push('<g opacity=".42">');
box(-2,5,.5,.9,.9,.9,steel);box(11,.2,1,.7,.7,.7,jade);box(5.4,11.2,1,.68,.68,.68,copper);box(11.3,4.5,-.6,1.2,1.2,1,steel);
pieces.push('</g>');
// Floating foundation, with exposed strata and a gridded concrete deck.
box(0,0,-1,10,8,.5,slate);
box(0,0,-.5,10,8,.46,stone);
for(let x=0;x<10;x++){
 for(let y=0;y<8;y++){
  let far=(x===0 || y===0 || x===9 || y===7);
  let color=far && ((x*3+y*7)%5!==1)?[(x+y)%2?'#99bba1':'#acccb2','#719977','#567964']:((x+y)%3?mist:stone);
  box(x,y,-.05,.99,.99,.09,color);
 }
 face(x+.03,8,-.9,.94,.32,x%3===0?'#788987':'#586965');
}
for(let y=0;y<8;y++)face(10,y+.025,-.87,.95,.24,y%3===0?'#2a4241':'#465958');
box(-.9,5.5,-.65,1.2,1,.7,jade);
box(2.1,8,-.66,1.1,1.05,.7,pine);
box(10,2,-.5,1,2,.55,slate);
tree(.12,.25,1.1);tree(1.02,.24,.82);tree(.1,1.84,.72);
box(1.3,.86,0,3.12,3.1,2.38,slate);
box(1.22,.78,2.37,3.3,3.3,.18,steel);
box(1.48,1.04,2.54,2.77,2.77,.14,mist);
fan(2.86,2.45,2.69,1.34);
for(let i=0;i<5;i++)face(1.65+i*.49,3.97,.75,.27,1.16,i%3===0?'#ffd796':'#89c6bf');
box(4.75,.62,0,3.3,2.3,2.55,steel);
box(4.71,.58,2.42,3.4,2.4,.26,slate);
tower(4.86,1,2.68,3.65);tower(6.6,1,2.68,2.94);
pieces.push('<g class="vapor">');
box(4.63,.86,6.72,.79,.79,.48,mist);box(4,.45,7.5,.95,.95,.45,stone);
box(6.62,.94,6.21,.58,.58,.51,mist);box(6.15,.9,7.02,.73,.73,.45,stone);
pieces.push('</g>');
box(4.23,2.35,0,3.13,2.03,2.98,mist);
box(4.18,2.3,2.87,3.23,2.13,.17,slate);
box(4.35,2.45,3.05,2.89,1.8,.07,steel);
for(let i=0;i<6;i++)roof(4.6+i*.42,2.73,3.13,.24,1.24,'#394d4c');
face(4.45,4.39,1.76,2.66,.78,'#364644');
for(let i=0;i<5;i++)face(4.56+i*.51,4.4,1.9,.39,.47,i%2?'#ffcc7d':'#feae5b');
face(7.37,2.63,.3,1.34,2.24,'#647675',true);
for(let i=0;i<6;i++)face(7.38,2.72,.56+i*.33,1.15,.12,'#435957',true);
duct([[3.8,4.16,1.7],[3.8,4.8,1.7],[5.62,4.8,1.7],[5.62,4.8,.17],[7.88,4.8,.17],[7.88,3.4,.17],[7.88,3.4,1.82],[8.68,3.4,1.82]]);
for(let x of [4.26,5.18])box(x,4.55,1.42,.16,.5,.55,slate);
box(7.93,1.47,0,1.57,2.54,1.85,jade);
box(7.85,1.39,1.75,1.73,2.7,.18,steel);
fan(8.715,2.72,1.96,.92);
for(let i=0;i<4;i++)face(9.51,1.75,.55+i*.23,1.89,.12,'#285948',true);
tree(.35,4.4,1.3);tree(.82,5.81,.86);
box(1.96,4.5,0,1.81,2.02,1.52,steel);
box(1.91,4.45,1.42,1.91,2.12,.19,slate);box(2.13,4.67,1.61,1.45,1.68,.12,chalk);
face(2.21,6.53,.2,1.3,.94,'#2d3e3c');face(2.39,6.54,.42,.9,.5,'#e89142');face(2.59,6.55,.51,.42,.28,'#ffde93');
duct([[2.8,5.53,1.8],[2.8,5.53,2.36],[2.8,4.65,2.36],[2.8,4.65,1.46],[2.8,3.98,1.46]],5);
box(4.09,5.31,0,4.67,1.1,.61,shadow);
for(let i=0;i<11;i++)roof(4.19+i*.41,5.41,.62,.29,.9,i%2?'#819491':'#a9b9b6');
for(let i=0;i<9;i++)face(4.31+i*.49,6.42,.18,.22,.21,'#e5a260');
cargo(4.6,5.45,.82,.64);cargo(6.18,5.45,.82,.64);
cargo(8,4.8,1.12);cargo(8.1,6.07,1.13);cargo(8.1,5.75,.93,1.14);
tree(9.58,3,1.1);tree(9.12,6.84,.93);
box(4.1,7.15,.04,.53,.53,.39,mist);box(4.68,7.45,.04,.42,.42,.21,slate);
pieces.push('</svg>');
fs.writeFileSync(new URL('../Desktop/Art/factory.svg',import.meta.url),pieces.join('\n')+'\n');
