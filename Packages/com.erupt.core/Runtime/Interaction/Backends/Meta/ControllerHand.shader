// The user's hand on a held controller (ControllerHands): a faint fill with a bright edge, so
// that the hand shows where the fingers are and hides neither the controller in it nor what
// is behind it. The edge is where the surface turns away from the eye, which on a hand is
// its outline and the sides of the fingers.
//
// Two passes. The first writes depth only: without it the far side of the hand and the
// fingers behind one another would all blend, and the hand would read as a tangle. The
// second shades the nearest surface. The queue is after the world-space UI, so a menu behind
// the hand is already drawn when the hand's depth is written, and shows through the fill.
//
// Colours come from the component, not from a material asset.
Shader "Erupt/Controller Hand"
{
    Properties
    {
        _FillColor("Fill colour (alpha = how much the hand covers)", Color) = (0.85, 0.9, 1, 0.06)
        _OutlineColor("Outline colour (alpha = how solid the edge is)", Color) = (1, 1, 1, 0.9)
        _OutlineSharpness("Outline sharpness (higher = thinner)", Range(0.5, 8)) = 4
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+100"
            "IgnoreProjector" = "True"
        }

        // URP draws this pass before the forward pass of the same object.
        Pass
        {
            Name "Depth"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ZTest LEqual
            Cull Back
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _FillColor;
                half4 _OutlineColor;
                half _OutlineSharpness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Hand"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Cull Back

            // The second pair is for the frame's alpha: over passthrough, alpha is what makes
            // a pixel the app's and not the room's, so the hand has to add to it.
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _FillColor;
                half4 _OutlineColor;
                half _OutlineSharpness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 viewDirWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionHCS = TransformWorldToHClip(positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.viewDirWS = GetWorldSpaceViewDir(positionWS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half facing = saturate(dot(normalize(input.normalWS), normalize(input.viewDirWS)));
                half edge = pow(1.0h - facing, _OutlineSharpness);
                return lerp(_FillColor, _OutlineColor, edge);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
