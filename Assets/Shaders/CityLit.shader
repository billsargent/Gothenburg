Shader "City/Lit"
{
    Properties{
        [MainTexture]_BaseMap("Base",2D)="white"{}
        [MainColor]_BaseColor("Color",Color)=(1,1,1,1)
        [Normal]_BumpMap("Normal",2D)="bump"{}
        _Smoothness("Smoothness",Range(0,1))=0.25
        _Spec("Spec",Range(0,1))=0.15
        _Refl("Reflect",Range(0,1))=0
        _Emission("Emission (x texture)",Float)=0
        _NightEmission("Night emission",Float)=0
        _Indoor("Indoor",Range(0,1))=0
        _Cutoff("Cutoff",Range(0,1))=0.4
        _Wind("Wind",Float)=0
        _Snow("Snow cover",Float)=1
        _Paint("Car paint mask in alpha",Float)=0
        _Wear("Wear 1 metal 2 paint 3 hull 4 tyre",Float)=0
        _Decid("Leaves that change with the seasons",Float)=1
        _PaintColor("Paint",Color)=(1,1,1,1)
        _Grime("Sign weathering",Float)=0
        [Enum(UnityEngine.Rendering.CullMode)]_Cull("Cull",Float)=2
        [Toggle(_NORMALMAP)]_UseNormal("Normal map",Float)=0
        [Toggle(_ALPHATEST_ON)]_AlphaTest("Alpha test",Float)=0
    }
    SubShader{
        Tags{"RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry"}
        HLSLINCLUDE
        #include "CityCommon.hlsl"
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
        CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST; half4 _BaseColor; half4 _PaintColor; half _Decid,_Grime,_Paint,_Wear,_Smoothness,_Spec,_Refl,_Emission,_NightEmission,_Indoor,_Cutoff,_Wind,_Snow,_Cull,_UseNormal,_AlphaTest;
        CBUFFER_END
        float _CityWind;
        float3 Windy(float3 wp, float3 os){
            float k=_Wind*saturate(os.y*0.25)*max(1,_CityWind*.6);
            wp.xz += k*0.12*float2(sin(_Time.y*1.3+wp.x*0.6+wp.y),cos(_Time.y*1.1+wp.z*0.7+wp.y));
            return wp;
        }

        // Procedural wear so flat metal, paint, hull and rubber read as real surfaces without extra textures
        half3 Wear(half3 alb,float3 wp,float3 op,half3 on,half3 gn,inout half smo,inout half spec){
            float3 an=abs(normalize(on)); float2 uv=an.y>.6?op.xz:(an.x>an.z?op.zy:op.xy); // object space, so moving vehicles keep their marks
            float n1=ValueNoise(uv*3.1),n2=ValueNoise(uv*13.7),big=ValueNoise(uv*.6+7.1);
            half low=saturate(1-op.y*.8);
            if(_Wear<1.5){
                float br=ValueNoise(float2(uv.x*2.5,uv.y*60))*.5+ValueNoise(float2(uv.x*9,uv.y*170))*.5;
                alb*=lerp(.84,1.08,br*.55+n1*.45);
                half rust=saturate(((big*.6+n2*.4)-.66+low*.22)*3);
                alb=lerp(alb,alb*half3(.62,.42,.30)+half3(.06,.025,0),rust*.7);
                smo*=lerp(lerp(.85,1.1,br),.35,rust); spec*=lerp(1,.45,rust);
            } else if(_Wear<2.5){
                alb*=lerp(.93,1.03,n1);
                half dirt=saturate(low*.55+(big-.55)*.6)*.55; alb=lerp(alb,alb*half3(.58,.52,.44),dirt);
                half chip=smoothstep(.84,.89,n2*.65+n1*.35)*(.15+low*.85); alb=lerp(alb,half3(.30,.29,.28),chip*.8);
                smo*=lerp(1,.45,saturate(dirt*1.5+chip)); spec*=lerp(1,.6,dirt);
            } else if(_Wear<3.5){
                float2 pc=float2(an.y>.6?uv.x:uv.x,uv.y)/float2(7.5,2.2); float2 f=abs(frac(pc)-.5);
                half seam=smoothstep(.488,.497,max(f.x*1.0,f.y)); half rivet=0;
                float2 rv=frac(float2(uv.x*2.5,uv.y)/float2(1,2.2)); rivet=step(abs(rv.y-.5)*2.2,.04)*step(abs(rv.x-.5),.08)*(1-step(.03,abs(frac(pc.y)-.5)-.47));
                half streak=saturate(ValueNoise(float2(uv.x*5,floor(pc.y)))*1.6-.9)*saturate(1-frac(pc.y)*1.4)*(1-an.y);
                alb*=lerp(.94,1.02,n1)*(1-seam*.28)*(1-rivet*.15);
                alb=lerp(alb,alb*half3(.66,.5,.38),streak*.55);
                smo*=1-streak*.5;
            } else {
                half3 n=normalize(on); float a=atan2(op.y,op.z);
                if(abs(n.x)<.6){ float g=frac(a*7.64+abs(op.x)*2.2); half groove=step(.62,g)*step(abs(op.x),.9); alb*=lerp(1,.55,groove)*lerp(.9,1.06,n2); smo=lerp(smo,.08,groove); }
                else { float r=length(op.yz); alb*=lerp(.92,1.06,ValueNoise(float2(a*20,r*30))); alb*=1-.12*step(.5,frac(r*9)); }
            }
            return alb;
        }
        ENDHLSL
        Pass{
            Name "ForwardLit" Tags{"LightMode"="UniversalForward"}
            Cull [_Cull]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            struct A{float4 p:POSITION;float3 n:NORMAL;float4 t:TANGENT;float2 uv:TEXCOORD0;half4 c:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;float3 wp:TEXCOORD1;half3 n:TEXCOORD2;half4 t:TEXCOORD3;half fog:TEXCOORD4;half4 c:COLOR;float3 op:TEXCOORD5;half3 on:TEXCOORD6;};
            V vert(A i){
                UNITY_SETUP_INSTANCE_ID(i);
                V o; float3 wp=TransformObjectToWorld(i.p.xyz);
                if(_Wind>0) wp=Windy(wp,i.p.xyz);
                o.wp=wp; o.p=TransformWorldToHClip(wp); o.n=TransformObjectToWorldNormal(i.n);
                o.t=half4(TransformObjectToWorldDir(i.t.xyz),i.t.w*GetOddNegativeScale());
                o.uv=TRANSFORM_TEX(i.uv,_BaseMap); o.fog=ComputeFogFactor(o.p.z); o.c=i.c; o.op=i.p.xyz; o.on=i.n; return o;
            }
            half4 frag(V i, bool front:SV_IsFrontFace):SV_Target{
                half4 b=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv);
                #ifdef _ALPHATEST_ON
                clip(b.a*_BaseColor.a-_Cutoff);
                if(_Wind>0&&_Indoor<.5) clip(Hash21(floor(i.wp.xz*2.3+i.wp.y*1.7))-SeasonBare(_Decid)); // broadleaf trees drop their leaves in autumn and winter
                #endif
                half3 alb=b.rgb*_BaseColor.rgb*i.c.rgb; if(_Wind>0&&_Indoor<.5) alb=SeasonLeaf(alb,i.wp,_Decid); else if(_Decid>1.5) alb=SeasonGrass(alb); alb*=lerp(half3(1,1,1),_PaintColor.rgb,b.a*_Paint); // _Decid 2 marks lawns
                if(_Grime>0){ // outdoor signs: sun fading that varies sign to sign, rain streaks running down, and the odd chip of bare primer
                    float2 q=float2(i.wp.x+i.wp.z,i.wp.y); half age=ValueNoise(floor(q*.3)*1.7+3.1)*.75+ValueNoise(q*.11)*.25;
                    half lum=dot(alb,half3(.3,.59,.11)); alb=lerp(alb,lum*half3(1.05,1.0,.88)+.04,_Grime*(.08+.32*age));
                    half streak=ValueNoise(float2(q.x*9,q.y*.8))*ValueNoise(float2(q.x*2.6,q.y*.35+5)); alb*=1-_Grime*.32*smoothstep(.22,.55,streak)*(.35+age);
                    half chip=smoothstep(.80,.86,ValueNoise(q*14+7)*.7+ValueNoise(q*43)*.3); alb=lerp(alb,half3(.74,.72,.68),chip*_Grime*.75*saturate(age*1.4-.2)); }
                half3 n=SafeNormalize(i.n); if(!front) n=-n; half3 gn=n;
                #ifdef _NORMALMAP
                half3 tn=UnpackNormal(SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,i.uv));
                half3 bt=cross(n,i.t.xyz)*i.t.w;
                n=normalize(tn.x*i.t.xyz+tn.y*bt+tn.z*n);
                #endif
                half3 v=GetWorldSpaceNormalizeViewDir(i.wp);
                half smoW=_Smoothness,specW=1; if(_Wear>.5) alb=Wear(alb,i.wp,i.op,i.on,gn,smoW,specW);
                half foam=0;
                if(_Wind<0&&gn.y>.7){ // open water: two layers of rolling ripples, calmer far away
                    float wd=distance(i.wp,_WorldSpaceCameraPos); float2 q=i.wp.xz; float t=_Time.y*.8; float amp=(.10+.05*_CityWind)/(1+wd*.012);
                    float2 w=float2(0,0); float2 d1=float2(.8,.6),d2=float2(-.5,.87),d3=float2(.2,-.98); float nz=ValueNoise(q*.09+t*.12)*6;
                    w+=d1*cos(dot(q,d1)*.55+t*1.5+nz); w+=d2*cos(dot(q,d2)*1.15+t*2.1+nz*1.7)*.8; w+=d3*cos(dot(q,d3)*2.6+t*3.1+nz*2.3)*.6/(1+wd*.02); float2 e=q*1.9+t*float2(.5,.35); w+=(float2(ValueNoise(e+float2(.15,0))-ValueNoise(e-float2(.15,0)),ValueNoise(e+float2(0,.15))-ValueNoise(e-float2(0,.15))))*3/(1+wd*.03);
                    n=normalize(half3(w.x*amp,1,w.y*amp)); alb*=lerp(.75,1.25,saturate(.5+.35*(w.x+w.y))*saturate(1.2-wd*.01)+.5*saturate(wd*.01-.2));
                    float2 su=(i.wp.xz+_CityShoreST.zw)*_CityShoreST.xy; float dep=10;
                    if(all(su>0)&&all(su<1)) dep=i.wp.y-SAMPLE_TEXTURE2D_LOD(_CityShore,sampler_CityShore,su,0).r;
                    if(dep<2.2){ // shallows turn clear turquoise, then foam rolls in to the shoreline
                        alb=lerp(half3(.30,.58,.56)*lerp(.85,1.1,ValueNoise(q*.4+t*.2)),alb,smoothstep(.3,2.2,dep));
                        float bn=ValueNoise(q*.12+float2(t*.05,0)); float band=frac(dep*.9-t*.22+bn*.7);
                        half lines=smoothstep(.78,.95,band)*saturate(1-dep/1.1); half edge=smoothstep(.55,0,dep);
                        half br=ValueNoise(q*1.6+float2(t*.4,t*.25))*.6+ValueNoise(q*5.3-t*.3)*.4;
                        foam=saturate(edge*(.55+.6*br)+lines*smoothstep(.35,.7,br))*saturate(1.3-wd*.006);
                        alb=lerp(alb,half3(.92,.95,.96),foam); n=normalize(lerp(n,gn,foam));
                    } } half ug=(saturate(-i.wp.y*.8-.05)*step(max(min(abs(i.wp.x),abs(i.wp.x-2808)),abs(i.wp.z)),324)); half indoor=max(_Indoor,ug);
                half smo=smoW; half lum=dot(b.rgb,half3(.3,.6,.1)); half spec=_Spec*(0.4+lum)*specW; half wet=0,pud=0;
                bool hard=_Spec>.03;
                if(_CityWet>.01&&indoor<.5){
                    half flat=smoothstep(.8,.97,gn.y); wet=_CityWet*lerp(.5,1,flat);
                    #ifndef _ALPHATEST_ON
                    if(hard&&_Emission+_NightEmission<.01&&_Snow>.75) pud=flat*saturate(smoothstep(.50,.68,ValueNoise(i.wp.xz*.22)*.65+ValueNoise(i.wp.xz*.9)*.35+_CityWet*.12-.12))*_CityWet;
                    #endif
                    alb*=lerp(1,.62,wet*saturate(1.2-_Refl)*(1-.35*_CityNight)); smo=lerp(smo,max(smo,.55+.3*pud),wet); spec=lerp(spec,max(spec,.22+.3*pud),wet);
                    n=normalize(lerp(n,gn,max(pud*.95,wet*.35)));
                    if(flat>.5&&_CityRain>.02&&_Snow>.75){ float dd=distance(i.wp,_WorldSpaceCameraPos); if(dd<20){ float2 rp=i.wp.xz*2.2; float2 off=0; for(int q=0;q<2;q++){ float2 ce=floor(rp),fr=frac(rp)-.5; float hs=Hash21(ce+q*17.3); float tt=frac(_Time.y*(.9+hs*.5)+hs*7); float2 pp=fr-(float2(hs,frac(hs*13.7))-.5)*.5; float L=length(pp); float ring=sin(saturate(1-abs(L-tt*.42)*14)*3.1416)*(1-tt)*step(hs,_CityRain+.15); off+=pp/max(L,.01)*ring; rp=rp*1.37+4.1; } n.xz+=off*.34*saturate(1.6-dd*.08)*lerp(.45,1,pud); n=normalize(n); } }
                }
                if(_CitySnow>.01&&indoor<.5&&_Snow>.01){
                    float nz=_Snow>.9?ValueNoise(i.wp.xz*.8)*.6+ValueNoise(i.wp.xz*3.1)*.4:.5; half cov=smoothstep(.45,.8,gn.y+(nz-.5)*.35)*saturate(_CitySnow*1.7-(1-nz)*.6)*_Snow;
                    if(_Snow>.9&&gn.y>.9&&i.wp.y<.1&&max(abs(i.wp.x),abs(i.wp.z))<320){ float2 g=abs(frac(i.wp.xz/78+.5)-.5)*78; bool onX=g.x<7,onZ=g.y<7; float tr=0; float2 w=abs(abs(g-1.9)-.78); if(onX) tr=max(tr,smoothstep(.42,.12,w.x)); if(onZ) tr=max(tr,smoothstep(.42,.12,w.y)); if(onX&&onZ) tr=max(tr,.55); cov*=1-tr*.8; alb=lerp(alb,half3(.42,.42,.43),tr*_CitySnow*.35*(onX||onZ)); }
                    alb=lerp(alb,half3(.60,.63,.69)*lerp(.86,1.08,nz),cov); spec=lerp(spec,.05,cov); smo=lerp(smo,.3,cov); n=normalize(lerp(n,gn,cov*.6)); pud*=1-cov; wet*=1-cov;
                }
                half gloss=exp2(smo*9+1);
                float4 sc=TransformWorldToShadowCoord(i.wp);
                Light m=GetMainLight(sc); m.shadowAttenuation*=1-ug;
                half indoorUp=n.y*0.5+0.5;
                half3 amb=lerp(SampleSH(n),_CityIndoorAmb.rgb*lerp(0.72,1.12,indoorUp)*(1+0.10*n.x-0.07*n.z),_Indoor); amb=lerp(amb,half3(.40,.405,.40)*lerp(.66,1.08,indoorUp)*(1+.10*n.x-.07*n.z),ug);
                half3 col=alb*amb;
                half ndl=saturate(dot(n,m.direction));
                half3 lc=m.color*(m.shadowAttenuation*ndl);
                #ifdef _ALPHATEST_ON
                lc=m.color*m.shadowAttenuation*saturate(dot(n,m.direction)*0.5+0.4)*0.9;
                #endif
                half3 h=SafeNormalize(m.direction+v);
                col+=lc*(alb+spec*pow(max(saturate(dot(n,h)),1e-4),gloss)*(1+smo*3));
                #if defined(_ADDITIONAL_LIGHTS)
                InputData inputData=(InputData)0; inputData.positionWS=i.wp; inputData.normalizedScreenSpaceUV=GetNormalizedScreenSpaceUV(i.p);
                uint pc=GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pc)
                    Light l=GetAdditionalLight(lightIndex,i.wp);
                    half nl=saturate(dot(n,l.direction)*0.85+0.15);
                    half3 hh=SafeNormalize(l.direction+v);
                    col+=l.color*(l.distanceAttenuation*nl)*(alb+spec*pow(max(saturate(dot(n,hh)),1e-4),gloss));
                LIGHT_LOOP_END
                #endif
                if(_Refl>0){
                    half fr=0.06+0.94*pow(max(1-saturate(dot(n,v)),1e-4),5);
                    half3 rd=reflect(-v,n);
                    col=lerp(col,lerp(CitySky(rd),lerp(_CityIndoorAmb.rgb,half3(.3,.3,.3),ug),indoor),_Refl*fr*(1-foam));
                }
                if(wet>.01&&hard&&gn.y>.6&&_Refl<.01){ half fw=.04+.96*pow(max(1-saturate(dot(n,v)),1e-4),4); float3 rr=reflect(-v,n); col=lerp(col,StreetMirror(i.wp,rr),min(.62,saturate(fw*lerp(.42,1.0,pud)*wet))); }
                col+=alb*(_Emission+_NightEmission*_CityNight);
                col=min(max(col,0),24); // keeps one bad normal from blowing up bloom
                col=lerp(MixFog(col,i.fog),col,ug);
                return half4(col,1);
            }
            ENDHLSL
        }
        Pass{
            Name "ShadowCaster" Tags{"LightMode"="ShadowCaster"}
            ColorMask 0 Cull [_Cull]
            HLSLPROGRAM
            #pragma vertex vs
            #pragma fragment fs
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            struct A{float4 p:POSITION;float3 n:NORMAL;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
            V vs(A i){UNITY_SETUP_INSTANCE_ID(i);V o;float3 wp=TransformObjectToWorld(i.p.xyz);if(_Wind>0)wp=Windy(wp,i.p.xyz);
                o.p=ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(wp,TransformObjectToWorldNormal(i.n),_LightDirection)));
                o.uv=TRANSFORM_TEX(i.uv,_BaseMap);return o;}
            half4 fs(V i):SV_Target{
                #ifdef _ALPHATEST_ON
                clip(SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv).a-_Cutoff);
                #endif
                return 0;}
            ENDHLSL
        }
        Pass{
            Name "DepthOnly" Tags{"LightMode"="DepthOnly"}
            ColorMask R Cull [_Cull]
            HLSLPROGRAM
            #pragma vertex vs
            #pragma fragment fs
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            struct A{float4 p:POSITION;float2 uv:TEXCOORD0;UNITY_VERTEX_INPUT_INSTANCE_ID};
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;};
            V vs(A i){UNITY_SETUP_INSTANCE_ID(i);V o;float3 wp=TransformObjectToWorld(i.p.xyz);if(_Wind>0)wp=Windy(wp,i.p.xyz);o.p=TransformWorldToHClip(wp);o.uv=TRANSFORM_TEX(i.uv,_BaseMap);return o;}
            half4 fs(V i):SV_Target{
                #ifdef _ALPHATEST_ON
                clip(SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv).a-_Cutoff);
                #endif
                return 0;}
            ENDHLSL
        }
    }
}
