// Distant trees: one upright card each, hidden where the real tree is drawn.
Shader "City/Billboard"
{
    Properties{ _BaseMap("Atlas",2D)="white"{} }
    SubShader{
        Tags{"RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest"}
        Pass{
            Tags{"LightMode"="UniversalForward"} Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "../Shaders/CityCommon.hlsl"
            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap); float _CityTreeNear; float3 _CityEye;
            CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            CBUFFER_END
            struct A{float4 p:POSITION;float2 uv:TEXCOORD0;float4 d:TEXCOORD1;}; // d: side, up, width, height
            struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;half fog:TEXCOORD1;half3 l:TEXCOORD2;float3 wp:TEXCOORD3;};
            V vert(A i){ V o; float3 w=TransformObjectToWorld(i.p.xyz); float2 to=w.xz-_WorldSpaceCameraPos.xz; float D=length(to); float2 r=float2(to.y,-to.x)/max(D,.01); float show=step(_CityTreeNear,distance(w.xz,_CityEye.xz)); float h=Hash21(floor(w.xz*3));
                w.xz+=r*(i.d.x*i.d.z*show); w.y+=i.d.y*i.d.w*show; o.wp=w; o.p=TransformWorldToHClip(w); o.uv=i.uv; o.fog=ComputeFogFactor(o.p.z);
                Light m=GetMainLight(); half3 n=normalize(half3(-to.x/max(D,.01)*.5,.75,-to.y/max(D,.01)*.5)); o.l=(SampleSH(n)+m.color*saturate(dot(n,m.direction)*.5+.4)*.9)*lerp(.6,1.05,i.d.y)*lerp(half3(.60,.70,.62),half3(.86,.82,.64),h); return o; }
            half4 frag(V i):SV_Target{ half4 b=SAMPLE_TEXTURE2D_BIAS(_BaseMap,sampler_BaseMap,i.uv,-.6); clip(b.a-.38); clip(Hash21(floor(i.wp.xz*1.3+i.wp.y*2.1))-SeasonBare(.55)); half3 alb=SeasonLeaf(b.rgb/max(b.a,.4),i.wp,.55); half sn=_CitySnow*saturate(ValueNoise(i.wp.xy*1.7+i.wp.z)*1.5-.45); alb=lerp(alb,half3(.6,.63,.68),sn*.75); return half4(MixFog(alb*i.l,i.fog),1); }
            ENDHLSL
        }
    }
}
