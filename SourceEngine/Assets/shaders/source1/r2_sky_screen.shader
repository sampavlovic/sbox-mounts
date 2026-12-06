// HEADER: Description = "Titanfall 2 projected sky cubemap screen (UnlitTwoTexture with cubemap $texture2)";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );
#include "sbox/common_features.slangh"
Feature( F_TRANSLUCENT, 0..1, "Blending" );
Feature( F_SOURCE_ALPHA_BLEND, 0..1, "Source 1" );
FeatureRule( Requires1( F_ADDITIVE_BLEND, F_TRANSLUCENT ), "Additive requires blending" );
FeatureRule( Requires1( F_SOURCE_ALPHA_BLEND, F_TRANSLUCENT ), "Alpha blending requires translucency" );

#define CUSTOM_MATERIAL_INPUTS
#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput world = ProcessVertex( v );
	world.vVertexColor.rgb = world.vVertexColor.rgb > 1
		? world.vVertexColor.rgb : pow( max( world.vVertexColor.rgb, 0 ), 2.2 );
	return FinalizeVertex( world );
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
StaticCombo( S_ADDITIVE_BLEND, F_ADDITIVE_BLEND, Sys( ALL ) );
StaticCombo( S_SOURCE_ALPHA_BLEND, F_SOURCE_ALPHA_BLEND, Sys( ALL ) );
DynamicComboRule( Requires1( S_ADDITIVE_BLEND, S_TRANSLUCENT ) );
DynamicComboRule( Requires1( S_SOURCE_ALPHA_BLEND, S_TRANSLUCENT ) );
#define BLEND_MODE_ALREADY_SET
#define DEPTH_STATE_ALREADY_SET
#define CULL_MODE_ALREADY_SET
#include "sbox/pixel.slangh"

RenderState( DepthEnable, true );
RenderState( DepthFunc, GREATER_EQUAL );
RenderState( DepthWriteEnable, !S_TRANSLUCENT );
RenderState( BlendEnable, S_TRANSLUCENT );
#if S_SOURCE_ALPHA_BLEND
	RenderState( SrcBlend, SRC_ALPHA );
#else
	RenderState( SrcBlend, ONE );
#endif
#if S_ADDITIVE_BLEND
	RenderState( DstBlend, ONE );
#elif S_SOURCE_ALPHA_BLEND
	RenderState( DstBlend, INV_SRC_ALPHA );
#else
	RenderState( DstBlend, ZERO );
#endif
RenderState( SrcBlendAlpha, ONE );
RenderState( DstBlendAlpha, INV_SRC_ALPHA );
#if S_RENDER_BACKFACES
	RenderState( CullMode, NONE );
#endif
BoolAttribute( renderbackfaces, F_RENDER_BACKFACES != 0 );

SamplerState g_sColor < Attribute( "g_tColorSampler" ); Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
SamplerState g_sTexture2 < Attribute( "g_tTexture2Sampler" ); Filter( TRILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); AddressW( CLAMP ); >;
CreateInputTexture2D( SourceColor, Srgb, 8, "None", "_color", "Source 1", Default4( 1, 1, 1, 1 ) );
CreateInputTextureCube( SourceTexture2Cube, Srgb, 8, "None", "_cube", "Source 1", Default4( 1, 1, 1, 1 ) );
Texture2D g_tColor < Channel( RGBA, Box( SourceColor ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
TextureCube g_tTexture2 < Channel( RGBA, Box( SourceTexture2Cube ), Srgb ); OutputFormat( RGBA8888 ); SrgbRead( true ); >;
TextureAttribute( RepresentativeTexture, g_tColor );

float3 g_vSourceColorTint < Default3( 1, 1, 1 ); >;
float g_flSourceAlpha < Default( 1 ); >;
float4 g_vSourceLayer1Color < Default4( 1, 1, 1, 1 ); >;
float4 g_vSourceLayer2Color < Default4( 1, 1, 1, 1 ); >;
float g_flSourceAddLayers < Default( 0 ); >;
float g_flSourceBoomtownScrolling < Default( 0 ); >;
float4 g_vSourceFresnel1 < Default4( 1, 0, 0, 0 ); >; // bias, scale, sharpness, enabled
float4 g_vSourceFresnel2 < Default4( 1, 0, 0, 0 ); >; // bias, scale, sharpness, enabled
float3 g_vSourceBaseTransformU < Default3( 1, 0, 0 ); >;
float3 g_vSourceBaseTransformV < Default3( 0, 1, 0 ); >;
float3 g_vSourceBaseScroll < Default3( 0, 0, 1 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	#if S_MODE_DEPTH
		return float4( 0, 0, 0, 1 );
	#else
		float3 uvCoord = float3( i.vTextureCoords.xy, 1 );
		float2 scrollOffset = g_vSourceBaseScroll.xy * g_flTime;
		scrollOffset += scrollOffset < 0 ? 1 - trunc( scrollOffset ) : 0;
		float2 uv = float2( dot( uvCoord, g_vSourceBaseTransformU ), dot( uvCoord, g_vSourceBaseTransformV ) )
			+ frac( scrollOffset ) * g_vSourceBaseScroll.z;
		if ( g_flSourceBoomtownScrolling > 0.5 )
			uv.y = ( uv.y - g_flTime * 0.25 ) * 8.0;
		float4 layer1 = g_tColor.Sample( g_sColor, uv ) * g_vSourceLayer1Color;

		// Sky screen cubemaps sample along the world view ray (window into a skybox, not a reflection).
		float3 world = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
		float3 fromCamera = world - g_vCameraPositionWs;
		float3 viewRay = fromCamera / max( length( fromCamera ), 1e-4 );
		float4 layer2 = g_tTexture2.SampleLevel( g_sTexture2, viewRay, 0 ) * g_vSourceLayer2Color;

		float fresnel1 = 1.0;
		float fresnel2 = 1.0;
		if ( g_vSourceFresnel1.w > 0.5 || g_vSourceFresnel2.w > 0.5 )
		{
			float3 normalWs = i.vNormalWs;
			float normalLen = length( normalWs );
			normalWs = normalLen > 1e-4 ? normalWs / normalLen : float3( 0, 0, 1 );
			float oneMinus = 1.0 - abs( dot( normalWs, -viewRay ) );
			float s = oneMinus * oneMinus;
			if ( g_vSourceFresnel1.w > 0.5 )
				fresnel1 = g_vSourceFresnel1.x + g_vSourceFresnel1.y * ( s * lerp( 1.0, s, g_vSourceFresnel1.z ) );
			if ( g_vSourceFresnel2.w > 0.5 )
				fresnel2 = g_vSourceFresnel2.x + g_vSourceFresnel2.y * ( s * lerp( 1.0, s, g_vSourceFresnel2.z ) );
		}

		float4 combined = g_flSourceAddLayers > 0.5
			? float4( layer1.rgb * layer1.a * fresnel1 + layer2.rgb * layer2.a * fresnel2, saturate( layer1.a * fresnel1 + layer2.a * fresnel2 ) )
			: ( layer1 * fresnel1 ) * ( layer2 * fresnel2 );
		float4 color = combined * float4( g_vSourceColorTint, saturate( g_flSourceAlpha ) ) * i.vVertexColor;
		#if !S_SOURCE_ALPHA_BLEND
			color.a = 1;
		#endif
		if ( g_bFogEnabled )
		{
			#if S_ADDITIVE_BLEND
				color.rgb *= Fog::Transmittance( world, i.vPositionSs.xy );
			#else
				color.rgb = Fog::Apply( world, i.vPositionSs.xy, color.rgb );
			#endif
		}
		return color;
	#endif
}
#endif
