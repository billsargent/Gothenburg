// Draws a model's plain colour, for baking tree cards.
Shader "Hidden/CityAlbedo"
{
    Properties{ _BaseMap("Base",2D)="white"{} _BaseColor("Color",Color)=(1,1,1,1) _Cutoff("c",Float)=.4 _Clip("clip",Float)=0 }
    SubShader{ Pass{ Cull Off ZWrite On ZTest LEqual
        HLSLPROGRAM
        #pragma vertex vs
        #pragma fragment fs
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap); half4 _BaseColor; float _Cutoff,_Clip;
        struct V{ float4 p:SV_POSITION; float2 uv:TEXCOORD0; float3 n:TEXCOORD1; };
        V vs(float4 p:POSITION,float3 n:NORMAL,float2 uv:TEXCOORD0){ V o; o.p=TransformObjectToHClip(p.xyz); o.uv=uv; o.n=TransformObjectToWorldNormal(n); return o; }
        half4 fs(V i):SV_Target{ half4 b=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv); if(_Clip>.5) clip(b.a-_Cutoff); return half4(b.rgb*_BaseColor.rgb*(.82+.25*normalize(i.n).y),1); }
        ENDHLSL } }
}
