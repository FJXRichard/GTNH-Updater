// Original launcher mark, generated as an ICO with antialiasing at each Windows size.
import fs from 'node:fs';
const top=[[32,10],[54,22],[32,34],[10,22]];
const left=[[10,28],[29,38],[29,55],[10,44]];
const right=[[54,28],[35,38],[35,55],[54,44]];
function inside(x,y,p){
 let v=false;
 for(let i=0,j=p.length-1;i<p.length;j=i++){
  const [xi,yi]=p[i],[xj,yj]=p[j];
  if(yi>y!==yj>y && x<(xj-xi)*(y-yi)/(yj-yi)+xi) v=!v;
 }
 return v;
}
function mark(x,y) {
 let dx=Math.max(14-x,0,x-50),dy=Math.max(14-y,0,y-50);
 if(dx*dx+dy*dy>196) return;
 if(inside(x,y,top))return [172,237,203];
 if(inside(x,y,left))return [246,249,248];
 if(inside(x,y,right))return [134,173,161];
 return [28,34,34];
}
function render(n){
 let pixels=Buffer.alloc(n*n*4),mask=Buffer.alloc(Math.ceil(n/32)*4*n);
 for(let y=0;y<n;y++)for(let x=0;x<n;x++){
  let c=[0,0,0],a=0;
  for(let i=0;i<4;i++)for(let j=0;j<4;j++){
   const col=mark((x+(i+.5)/4)*64/n,(y+(j+.5)/4)*64/n);
   if(col){a++; for(let k=0;k<3;k++)c[k]+=col[k]}
  }
  const off=((n-y-1)*n+x)*4;
  if(a)for(let k=0;k<3;k++)pixels[off+k]=Math.round(c[2-k]/a);
  pixels[off+3]=Math.round(255*a/16);
 }
 const header=Buffer.alloc(40);
 header.writeUInt32LE(40);header.writeUInt32LE(n,4);header.writeUInt32LE(2*n,8);
 header.writeUInt16LE(1,12);header.writeUInt16LE(32,14);header.writeUInt32LE(pixels.length,20);
 return Buffer.concat([header,pixels,mask]);
}
let sizes=[16,20,24,32,48,64,128,256], data=sizes.map(render), head=Buffer.alloc(6+sizes.length*16);
head.writeUInt16LE(1,2);head.writeUInt16LE(sizes.length,4);
let offset=head.length;
data.forEach((buf,i)=>{
 let at=6+16*i;
 head[at]=head[at+1]=sizes[i]%256;head.writeUInt16LE(1,at+4);head.writeUInt16LE(32,at+6);head.writeUInt32LE(buf.length,at+8);head.writeUInt32LE(offset,at+12);
 offset+=buf.length;
});
fs.writeFileSync(new URL('../Desktop/Art/icon.ico',import.meta.url),Buffer.concat([head,...data]));
