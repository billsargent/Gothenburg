// Opaque window with a parallax "room" behind the glass: depth for every window, no extra geometry.
Shader "City/Window"
{
    Properties{ _RoomDepth("Room depth",Float)=1.2 _Shop("Shop look",Range(0,1))=0 _Tower("Tower",Range(0,1))=0 }
    SubShader{
        Tags{"RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry"}
        Pass{
            Tags{"LightMode"="UniversalForward"}
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "CityCommon.hlsl"
            CBUFFER_START(UnityPerMaterial)
            half _RoomDepth,_Shop,_Tower;
            CBUFFER_END
            struct A{float4 p:POSITION;float3 n:NORMAL;float2 uv:TEXCOORD0;half4 c:COLOR;};
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float3 wp:TEXCOORD1;float3 n:TEXCOORD2;half fog:TEXCOORD3;half4 c:COLOR;};
            V vert(A i){V o;o.wp=TransformObjectToWorld(i.p.xyz);o.p=TransformWorldToHClip(o.wp);o.n=TransformObjectToWorldNormal(i.n);o.uv=i.uv;o.c=i.c;o.fog=ComputeFogFactor(o.p.z);return o;}
            half4 frag(V i):SV_Target{
                float3 n=normalize(i.n), v=GetWorldSpaceNormalizeViewDir(i.wp);
                float3 t=normalize(cross(n,float3(0,1,0)));
                float3 d=float3(-dot(v,t),-v.y,max(dot(v,n),0.05));   // into the room (+z in)
                float2 cell=floor(i.uv*.9999); i.uv=i.uv*.9999-cell; float r=frac(i.c.r+Hash21(cell+3.1)*(dot(cell,cell)>0)), r2=frac(i.c.g+Hash21(cell+9.7)*(dot(cell,cell)>0));
                float2 uv0=i.uv; i.uv=lerp(i.uv,saturate((i.uv-float2(.14,.2))/float2(.72,.6)),_Tower); float3 o=float3(i.uv*2-1,0);
                // box -1..1 in xy, depth 0.._RoomDepth*2
                float D=_RoomDepth*2;
                float3 inv=1/(d+1e-4*(d==0));
                float tx=(sign(d.x)-o.x)*inv.x, ty=(sign(d.y)-o.y)*inv.y, tz=D*inv.z;
                float tm=min(tx,min(ty,tz));
                float3 h=o+d*tm;
                half3 wall=lerp(half3(.62,.56,.48),half3(.48,.53,.58),r2);
                wall=lerp(wall,half3(.85,.78,.66),_Shop);
                half3 room;
                float depth=saturate(h.z/D);
                if(tm==tz){
                    room=wall;
                    float2 g=floor((h.xy*0.5+0.5)*float2(6,4));
                    float k=Hash21(g+r*37);
                    float2 f=frac((h.xy*0.5+0.5)*float2(6,4));
                    float inb=step(.08,f.x)*step(f.x,.92)*step(.12,f.y);
                    half3 item=0.5+0.5*cos(6.28*(k+half3(0,.33,.67)));
                    room=lerp(room,item*0.55+0.1,inb*step(1-_Shop*0.75-0.18,k));
                } else if(tm==ty) room=d.y<0? lerp(half3(.30,.22,.16),half3(.4,.36,.32),r2):half3(.8,.78,.74);
                else { room=wall*.8; room=lerp(room,room*.45,step(.35,frac(h.z*1.1+r))*step(h.y,.2)); }
                room*=lerp(1.0,0.55,depth);
                float lr=frac(r*7.7+r2); float lit;
                if(_Shop>.5) lit=step(0.55-_Shop,lr);
                else { // each flat switches on some time in the evening and off late at night; a few are up early, a few never sleep
                    float hh=_CityHour<12?_CityHour+24:_CityHour; float on=17.0+lr*4.2, off=22.0+frac(r2*13.1+r*3.7)*4.2;
                    float eve=step(on,hh)*step(hh,off)*step(.18,lr); float morn=step(.7,frac(r*3.1+r2*5.3))*step(5.2+lr*1.6,_CityHour)*step(_CityHour,8.3); float owl=step(.94,frac(r2*7.3+r*2.1));
                    lit=max(max(eve,morn),owl); }
                half3 day=room*(0.30+0.35*_Shop);
                half3 nightc=room*half3(1.9,1.5,1.0)*lerp(.06,1.1,lit);
                room=lerp(day,nightc,_CityNight);
                // curtains
                if(_Shop<.5){
                    float cw=r2*0.55;
                    float cx=abs(i.uv.x*2-1);
                    if(cx>1-cw){ half s=.75+.25*sin(i.uv.x*70); room=lerp(half3(.72,.68,.62),half3(.45,.5,.6),frac(r*5))*s*lerp(.55,.12+.7*lit,_CityNight); }
                    if(i.uv.y>1-0.5*frac(r*3.3)*step(.4,r)) room=half3(.7,.68,.64)*lerp(.6,.1+.7*lit,_CityNight)*(.9+.1*step(.5,frac(i.uv.y*24)));
                }
                half fr=0.07+0.75*pow(max(1-saturate(dot(n,v)),1e-4),3);
                half3 rd=reflect(-v,n);
                half3 col=lerp(room,CitySky(rd),fr);
                Light m=GetMainLight(); half3 hh=normalize(m.direction+v);
                col+=m.color*pow(max(saturate(dot(n,hh)),1e-4),200)*.8;
                if(_Tower>.5){ half2 f=step(half2(.14,.2),uv0)*step(uv0,half2(.86,.8)); half cb=frac(i.c.b*5.0); half3 w=cb<.2?half3(.46,.20,.14):cb<.4?half3(.62,.52,.40):cb<.6?half3(.36,.38,.42):cb<.8?half3(.66,.63,.58):half3(.30,.17,.13); half3 wc=w*(SampleSH(n)+m.color*saturate(dot(n,m.direction))); col=lerp(wc,col,f.x*f.y);} col=MixFog(col,i.fog);
                return half4(col,1);
            }
            ENDHLSL
        }
    }
}
