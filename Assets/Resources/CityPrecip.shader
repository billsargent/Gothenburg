// Rain streaks and snowflakes in a box that follows the camera. One draw call.
Shader "City/Precip"
{
    SubShader{ Tags{"RenderPipeline"="UniversalPipeline" "Queue"="Transparent+30"}
        Pass{ Tags{"LightMode"="UniversalForward"} Blend SrcAlpha OneMinusSrcAlpha ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "../Shaders/CityCommon.hlsl"
            float4 _PrecipOff, _PrecipVel; // xyz, w: amount / snow
            float _PrecipNear;
            struct A{float4 p:POSITION;float2 uv:TEXCOORD0;}; struct V{float4 p:SV_POSITION;float2 uv:TEXCOORD0;half a:TEXCOORD1;};
            V vert(A i){ V o; float3 box=float3(26,15,26); float snow=_PrecipVel.w; float3 cam=_WorldSpaceCameraPos; float k=.8+.4*frac(i.p.x*71.3);
                float3 w=i.p.xyz*box+_PrecipOff.xyz*k; w.xz+=snow*.5*sin(_Time.y*float2(1.1,.9)+i.p.yz*40);
                float3 q=frac((w-cam)/box)*box-box*.5+cam+float3(0,2,0);
                float3 ax=normalize(_PrecipVel.xyz); float3 to=normalize(cam-q); float3 sd=normalize(cross(ax,to)+1e-5); float3 up=ax;
                if(snow>.5){ sd=UNITY_MATRIX_V[0].xyz; up=UNITY_MATRIX_V[1].xyz; }
                float2 sz=snow>.5? (.018+.022*i.p.y).xx : float2(.009,.34+.2*i.p.y);
                float d=distance(cam,q);
                bool dead=frac(i.p.x*913.7+i.p.z*77.1)>_PrecipOff.w||d<_PrecipNear||q.y<.02;
                q+=sd*((i.uv.x*2-1)*sz.x)+up*((i.uv.y*2-1)*sz.y);
                o.p=dead?float4(0,0,-10,1):TransformWorldToHClip(q); o.uv=i.uv; o.a=saturate((13.5-d)*.25)*saturate((d-1)*.45); return o; }
            half4 frag(V i):SV_Target{ float2 q=i.uv*2-1; half a=_PrecipVel.w>.5? saturate((1-dot(q,q))*1.6)*.9 : (1-abs(q.x))*(1-q.y*q.y)*.34;
                half3 c=lerp(_CitySkyHor.rgb,_CitySkyTop.rgb,.2)*lerp(1.15,1.25,_PrecipVel.w)+lerp(.05,.16,_CityNight)+_PrecipVel.w*.06; return half4(c,a*i.a); }
            ENDHLSL
        } }
}
