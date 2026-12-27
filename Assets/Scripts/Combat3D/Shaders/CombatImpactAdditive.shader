// 전투 명중 임시 효과(섬광·검 궤적·속도선·발사체·지원 고리) 전용. URP Unlit 가산, ZWrite Off.
// CombatImpactEffects가 절차 생성한 부드러운 원형 텍스처를 _MainTex로 쓴다. 정점 색(LineRenderer) × _Color.
// [임시] 완성 VFX 아님: CombatImpactEffects의 머티리얼 필드에 다른 머티리얼을 넣으면 교체된다.
Shader "Combat3D/ImpactAdditive"
{
    Properties
    {
        _MainTex ("Soft Mask", 2D) = "white" {}
        [HDR] _Color ("Color", Color) = (1, 1, 1, 1)
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("ZTest", Float) = 8
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+50" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ImpactAdditive"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            ZTest [_ZTest]
            Cull Off
            ColorMask RGB

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _Color;
                float _ZTest;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 m = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                half4 c = m * i.color * _Color;
                return half4(c.rgb, saturate(c.a));
            }
            ENDHLSL
        }
    }
}
