#ifndef CITY_COMMON
#define CITY_COMMON
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
// Time-of-day globals, driven by DayNight.cs
half4 _CitySkyTop, _CitySkyHor, _CityGround, _CityIndoorAmb;
half _CityNight;
half3 CitySky(half3 r){
    half3 up = lerp(_CitySkyHor.rgb,_CitySkyTop.rgb,saturate(r.y*1.6));
    return r.y>0? up : lerp(_CitySkyHor.rgb,_CityGround.rgb,saturate(-r.y*5));
}
float Hash21(float2 p){ p=frac(p*float2(123.34,456.21)); p+=dot(p,p+45.32); return frac(p.x*p.y); }
// Weather globals, driven by Weather.cs
float _CityWet,_CityRain,_CitySnow;
TEXTURE2D(_CityShore); SAMPLER(sampler_CityShore); float4 _CityShoreST;
float ValueNoise(float2 p){ float2 i=floor(p),f=frac(p); f=f*f*(3-2*f); return lerp(lerp(Hash21(i),Hash21(i+float2(1,0)),f.x),lerp(Hash21(i+float2(0,1)),Hash21(i+1),f.x),f.y); }

// Seasons: x spring, y summer, z autumn, w winter (weights sum to 1). decid 0 keeps evergreens as they are.
half4 _CitySeason; float _CityHour;
half3 SeasonLeaf(half3 c,float3 wp,half decid){ half l=dot(c,half3(.3,.59,.11)); float h=Hash21(floor(wp.xz/5)+3.7);
    half3 aut=h<.4?half3(.95,.60,.16):(h<.75?half3(.86,.34,.12):half3(.86,.76,.26)); half3 spr=c*half3(.92,1.12,.80); if(h>.86) spr=lerp(spr,half3(1,.80,.86)*l*2.2,.55);
    half3 win=lerp(c*half3(.82,.86,.80),l*half3(1.05,.78,.50)*1.25,decid);
    return spr*_CitySeason.x+c*_CitySeason.y+lerp(c,aut*l*2.1,decid)*_CitySeason.z+win*_CitySeason.w; }
half SeasonBare(half decid){ return decid*(_CitySeason.w*.82+_CitySeason.z*.18); }
half3 SeasonGrass(half3 c){ half l=dot(c,half3(.3,.59,.11)); return c*half3(.94,1.08,.88)*_CitySeason.x+c*_CitySeason.y+lerp(c,l*half3(1.25,1.05,.55),.62)*_CitySeason.z+lerp(c,l*half3(.95,.93,.78),.7)*_CitySeason.w; }
// City grid: 8x8 blocks on a 78 m pitch, buildings reach 28 m from each block centre (City.cs). One bit per built-up block.
float _CityBlocks[16]; // the second city is 36 blocks east of the first
 float4x4 _CityRoomM; float4 _CityRoomS;
bool OpenBlock(float2 c){ float k=c.x>18?1:0; c.x-=k*36; if(any(c<0)||any(c>7)) return true; return fmod(floor(_CityBlocks[(int)(c.y+k*8)]/exp2(c.x)+.01),2)<.5; }
bool InRoom(float3 p){ if(_CityRoomS.x<=0) return false; float3 l=mul(_CityRoomM,float4(p,1)).xyz; return abs(l.x)<_CityRoomS.x&&l.y<_CityRoomS.y&&l.z>0&&l.z<_CityRoomS.z; }
bool InBlock(float3 p){ if(InRoom(p)) return true; float2 c=floor((p.xz+312)/78); float2 l=abs(p.xz-(c*78-273)); return l.x<28.1&&l.y<28.1&&l.y>7.9&&p.y<30&&!OpenBlock(c); }
// What a wet street mirrors: the facades across the road, or the sky above them.
void MirrorBlock(float2 c,float3 p,float3 r,inout float tb,inout float2 cb){
    if(OpenBlock(c)) return; float2 m=c*78-273, inv=1/(r.xz+1e-4*(abs(r.xz)<1e-4)); float2 t0=(m-28-p.xz)*inv, t1=(m+28-p.xz)*inv; float2 a=min(t0,t1),b=max(t0,t1); float tn=max(a.x,a.y),tf=min(b.x,b.y);
    if(tn>0&&tn<tf&&tn<tb){ tb=tn; cb=c; } }
half3 StreetMirror(float3 p,float3 r){
    r.y=max(r.y,.02); half3 sky=CitySky(r); float2 c=floor((p.xz+312)/78), s=sign(p.xz-(c*78-273)); float tb=1e5; float2 cb=0;
    MirrorBlock(c,p,r,tb,cb); MirrorBlock(c+float2(s.x,0),p,r,tb,cb); MirrorBlock(c+float2(0,s.y),p,r,tb,cb);
    if(tb>9e4) return sky; float3 h=p+r*tb; float u=dot(h.xz,float2(1,1)); float part=floor(u/18.7); float k=Hash21(cb+part); float top=9+k*9;
    half3 wall=lerp(half3(.42,.26,.2),half3(.55,.52,.47),frac(k*5.3))*lerp(.55,.10,_CityNight); float2 g=float2(u/2.6,h.y/3.2); float2 f=frac(g); float win=step(.25,f.x)*step(f.x,.75)*step(.25,f.y)*step(f.y,.8); float lit=step(.55,Hash21(floor(g)+cb)); half3 wc=lerp(sky*.35,half3(1.0,.78,.48)*lit*.9,_CityNight);
    if(h.y<4){ win=step(.06,f.x)*step(.55,h.y)*step(h.y,3); float bay=Hash21(float2(floor(u/18.7),cb.x*7+cb.y)); wc=lerp(half3(.26,.25,.23),half3(.55,.42,.26)*(.35+.65*bay)*(1-.5*abs(h.y-1.8)),_CityNight); }
    return lerp(lerp(wall,wc,win),sky,smoothstep(top-.3,top+.3,h.y)); }
#endif
