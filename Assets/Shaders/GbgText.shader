// Sign lettering: glyph quads that sample the dynamic font atlas (alpha only), coloured by vertex colour.
// Alpha-tested so letters sort and fog like normal geometry.
Shader "Gbg/Text"
{
    Properties{ _MainTex("Font atlas",2D)="white"{} _Cutoff("Cutoff",Range(0,1))=0.5 }
    SubShader{
        Tags{"RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest"}
        Pass{
            Tags{"LightMode"="UniversalForward"}
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "CityCommon.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST; half _Cutoff;
            CBUFFER_END
            struct A{float4 p:POSITION;float2 uv:TEXCOORD0;half4 c:COLOR;};
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;half4 c:COLOR;half fog:TEXCOORD1;};
            V vert(A i){V o;float3 wp=TransformObjectToWorld(i.p.xyz);o.p=TransformWorldToHClip(wp);o.uv=i.uv;o.c=i.c;o.fog=ComputeFogFactor(o.p.z);return o;}
            half4 frag(V i):SV_Target{
                half a=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,i.uv).a;
                clip(a-_Cutoff);
                half3 col=i.c.rgb*lerp(1,.35,_CityNight);
                return half4(MixFog(col,i.fog),1);
            }
            ENDHLSL
        }
    }
}
