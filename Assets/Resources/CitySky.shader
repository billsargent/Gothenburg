Shader "City/Sky"
{
    Properties{ _Cloud("Cloud",Range(0,1))=.5 }
    SubShader{
        Tags{"Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox"}
        Cull Off ZWrite Off
        Pass{
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "../Shaders/CityCommon.hlsl"
            half _Cloud; float _CityOvercast,_CityFlash; float4 _CitySunDir; half4 _CitySunCol;
            struct V{float4 p:SV_POSITION;float3 d:TEXCOORD0;};
            V vert(float4 p:POSITION){V o;o.p=TransformObjectToHClip(p.xyz);o.d=p.xyz;return o;}
            float N(float2 p){float2 i=floor(p),f=frac(p);f=f*f*(3-2*f);
                return lerp(lerp(Hash21(i),Hash21(i+float2(1,0)),f.x),lerp(Hash21(i+float2(0,1)),Hash21(i+float2(1,1)),f.x),f.y);}
            half4 frag(V i):SV_Target{
                float3 d=normalize(i.d);
                half3 c=CitySky(float3(d.x,max(d.y,.004),d.z));
                float s=saturate(dot(d,_CitySunDir.xyz));
                c+=_CitySunCol.rgb*(pow(s,900)*6+pow(s,24)*.22+pow(s,5)*.10);
                if(d.y>0.015){
                    float2 u=d.xz/(d.y+.18)*1.5+_Time.y*.006;
                    float f=N(u)*.55+N(u*2.1+3)*.28+N(u*4.3+7)*.14+N(u*8.7)*.06;
                    half cl=smoothstep(lerp(.50,.02,_CityOvercast),lerp(.80,.42,_CityOvercast),f)*saturate(d.y*5)*max(_Cloud,_CityOvercast);
                    half3 cc=lerp(_CitySkyHor.rgb*1.15+_CitySunCol.rgb*.25,_CitySkyTop.rgb*.9+_CitySunCol.rgb*.12,smoothstep(.6,.95,f));
                    half3 oc=lerp(_CitySkyHor.rgb,_CitySkyTop.rgb,.35)*lerp(.72,1.12,f); cc=lerp(cc,oc,saturate(_CityOvercast*1.3)); c=lerp(c,cc,cl*lerp(.85,1,_CityOvercast)); c+=_CityFlash*half3(.55,.6,.75)*(.4+f);
                    float2 g=d.xz/(d.y+.3)*90; float st=Hash21(floor(g));
                    float2 gf=frac(g)-.5;
                    c+=step(.985,st)*smoothstep(.22,0,length(gf))*_CityNight*(1-cl)*(1-saturate(_CityOvercast*1.2))*.9;
                }
                return half4(c,1);
            }
            ENDHLSL
        }
    }
}
