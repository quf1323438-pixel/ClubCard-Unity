// 공기 중 스포트 빔 + 바닥 빛 고임(URP Unlit 투명, 가산). CombatSpotlightBeam 전용.
// _Shape 0 = 빔(단위 원기둥 메시를 정점에서 원뿔대로 변형, 위 좁고 아래 넓음). 1 = 바닥 원판(uv -1..1).
// 빔은 기본 Cull Front(뒤쪽 면만): 배우 뒤쪽 반원만 그려져 배우가 깊이로 가린다 → 얼굴·색 위에 빛막이 덮이지 않는다.
// ZWrite Off, ColorMask RGB(RenderTexture alpha 보존). 색은 LDR·낮은 alpha라 bloom 폭발을 피한다.
Shader "Combat3D/SpotBeam"
{
    Properties
    {
        [HDR] _Color ("Color", Color) = (1, 0.86, 0.62, 1)
        _Alpha ("Alpha", Range(0, 1)) = 0.12
        _Shape ("Shape 0 beam 1 pool", Float) = 0
        _TopRatio ("Top radius / base radius", Range(0.01, 1)) = 0.18
        _SideFade ("Side fade (power)", Range(0.1, 8)) = 1.6
        _TipFade ("Tip fade (fraction of length)", Range(0.001, 1)) = 0.35
        _FloorFade ("Floor fade (fraction of length)", Range(0.001, 1)) = 0.18
        _PoolSoft ("Pool soft edge (fraction of radius)", Range(0.01, 1)) = 0.6
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Name "SpotBeam"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]
            ColorMask RGB
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Alpha;
                float _Shape;
                float _TopRatio;
                half _SideFade;
                half _TipFade;
                half _FloorFade;
                half _PoolSoft;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 p = v.positionOS.xyz;
                float3 n = float3(0, 1, 0);
                if (_Shape < 0.5)
                {
                    // 단위 원기둥(xy 단위원, z 0..1, uv.y = z) → 원뿔대. r(z) = lerp(top, 1, z).
                    float r = lerp(_TopRatio, 1.0, v.uv.y);
                    n = normalize(float3(p.xy, -(1.0 - _TopRatio)));
                    p.xy *= r;
                }
                o.positionWS = TransformObjectToWorld(p);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(n);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half a;
                if (_Shape < 0.5)
                {
                    float3 viewDir = normalize(GetWorldSpaceViewDir(i.positionWS));
                    half facing = abs(dot(normalize(i.normalWS), viewDir));   // 중앙 1, 윤곽 0
                    half side = pow(saturate(facing), _SideFade);
                    half tip = smoothstep(0.0, _TipFade, i.uv.y);              // 위쪽 끝 부드럽게
                    half floorEdge = 1.0 - smoothstep(1.0 - _FloorFade, 1.0, i.uv.y); // 바닥 닿는 곳 부드럽게
                    a = side * tip * floorEdge;
                }
                else
                {
                    half r = length(i.uv);
                    a = 1.0 - smoothstep(1.0 - _PoolSoft, 1.0, r);
                    a *= a;
                }
                a = saturate(a * _Alpha * _Color.a);
                return half4(_Color.rgb, a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
