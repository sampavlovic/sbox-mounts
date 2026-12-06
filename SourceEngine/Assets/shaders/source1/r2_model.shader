// HEADER: Description = "Titanfall 2 (RTech) material: _col albedo, _nml BC5 normal, _gls gloss, _spc specular colour, _ao, _cav, _ilm emissive, _opa opacity";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );
#include "sbox/common_features.slangh"
Feature( F_ALPHA_TEST, 0..1, "Rendering" );
Feature( F_TRANSLUCENT, 0..1, "Rendering" );
Feature( F_ADDITIVE, 0..1, "Rendering" );
Feature( F_DOUBLE_SIDED, 0..1, "Rendering" );
Feature( F_LIGHTMAP, 0..1, "Lighting" );
Feature( F_NO_DEPTH_TEST, 0..1, "Rendering" );
Feature( F_R2_DECAL, 0..1, "Rendering" );

#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
	float4 vR2VertexColor : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
	float2 vR2LightmapUv : TEXCOORD16;
	float4 vR2VertexColor : COLOR0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "sbox/vertex.slangh"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput o = ProcessVertex( v );
	o.vR2LightmapUv = v.vTexCoord2;
	o.vR2VertexColor = v.vR2VertexColor;
	return FinalizeVertex( o );
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
#include "sbox/pixel.slangh"

StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
StaticCombo( S_ADDITIVE, F_ADDITIVE, Sys( ALL ) );
StaticCombo( S_DOUBLE_SIDED, F_DOUBLE_SIDED, Sys( ALL ) );
StaticCombo( S_LIGHTMAP, F_LIGHTMAP, Sys( ALL ) );
StaticCombo( S_NO_DEPTH_TEST, F_NO_DEPTH_TEST, Sys( ALL ) );

#if S_ADDITIVE
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, ONE );
	RenderState( DepthWriteEnable, false );
#elif S_TRANSLUCENT
	// Premultiplied, as Respawn's translucent materials blend (ONE, INV_SRC_ALPHA).
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, ONE );
	RenderState( DstBlend, INV_SRC_ALPHA );
	RenderState( DepthWriteEnable, false );
#endif

#if S_DOUBLE_SIDED
	RenderState( CullMode, NONE );
#endif

// Decals lie on the surfaces they mark; Respawn biases their depth so they win, as Source's decals are (see lightmappedgeneric).
RenderState( DepthBias, F_R2_DECAL ? 250 : 0 );
RenderState( SlopeScaleDepthBias, F_R2_DECAL ? 0.5 : 0 );
RenderState( DepthBiasClamp, F_R2_DECAL ? 0.0005 : 0 );

// Drawn over whatever is in front, as the guns' RUI screens are (see AmmoCounter).
#if S_NO_DEPTH_TEST
	RenderState( DepthEnable, false );
#endif

SamplerState g_sSampler < Filter( Anisotropic ); AddressU( WRAP ); AddressV( WRAP ); >;

CreateInputTexture2D( Color, Srgb, 8, "None", "_col", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tColor < Channel( RGBA, Box( Color ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

// BC5 tangent-space normal: X in red, Y in green (DirectX convention, as in Source)
CreateInputTexture2D( Normal, Linear, 8, "None", "_nml", ",0/,0/0", Default4( 0.5, 0.5, 1.0, 1.0 ) );
Texture2D g_tNormal < Channel( RGBA, Box( Normal ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Gloss, Linear, 8, "None", "_gls", ",0/,0/0", Default4( 0.3, 0.3, 0.3, 1.0 ) );
Texture2D g_tGloss < Channel( RGBA, Box( Gloss ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Specular, Srgb, 8, "None", "_spc", ",0/,0/0", Default4( 0.04, 0.04, 0.04, 1.0 ) );
Texture2D g_tSpecular < Channel( RGBA, Box( Specular ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( Occlusion, Linear, 8, "None", "_ao", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tOcclusion < Channel( RGBA, Box( Occlusion ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Cavity, Linear, 8, "None", "_cav", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tCavity < Channel( RGBA, Box( Cavity ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Emissive, Srgb, 8, "None", "_ilm", ",0/,0/0", Default4( 0.0, 0.0, 0.0, 1.0 ) );
Texture2D g_tEmissive < Channel( RGBA, Box( Emissive ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( Opacity, Linear, 8, "None", "_opa", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tOpacity < Channel( RGBA, Box( Opacity ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( LayerBlend, Linear, 8, "None", "_bm", ",0/,0/0", Default4( 0.0, 0.0, 0.0, 1.0 ) );
Texture2D g_tLayerBlend < Channel( RGBA, Box( LayerBlend ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Color2, Srgb, 8, "None", "_col2", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
Texture2D g_tColor2 < Channel( RGBA, Box( Color2 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

CreateInputTexture2D( Normal2, Linear, 8, "None", "_nml2", ",0/,0/0", Default4( 0.5, 0.5, 1.0, 1.0 ) );
Texture2D g_tNormal2 < Channel( RGBA, Box( Normal2 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Gloss2, Linear, 8, "None", "_gls2", ",0/,0/0", Default4( 0.3, 0.3, 0.3, 1.0 ) );
Texture2D g_tGloss2 < Channel( RGBA, Box( Gloss2 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

CreateInputTexture2D( Specular2, Srgb, 8, "None", "_spc2", ",0/,0/0", Default4( 0.04, 0.04, 0.04, 1.0 ) );
Texture2D g_tSpecular2 < Channel( RGBA, Box( Specular2 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

// Baked sky lightmap (rBSP lump 0x62): colour with an RGBM-style scale in alpha, and a world-space dominant
// direction whose length is its strength. Decoded as the game's world shaders do.
SamplerState g_sLightmapSampler < Filter( Bilinear ); AddressU( CLAMP ); AddressV( CLAMP ); >;
CreateInputTexture2D( LightmapColor, Linear, 8, "None", "_lm", ",0/,0/0", Default4( 0.0, 0.0, 0.0, 0.0 ) );
Texture2D g_tLightmapColor < Channel( RGBA, Box( LightmapColor ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
CreateInputTexture2D( LightmapDirection, Linear, 8, "None", "_lmd", ",0/,0/0", Default4( 0.5, 0.5, 0.5, 0.0 ) );
Texture2D g_tLightmapDirection < Channel( RGBA, Box( LightmapDirection ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
float3 g_vSkyLightColor < Default3( 0.0, 0.0, 0.0 ); >;
float g_flLightmapScale < Default( 1.0 ); Range( 0.0, 16.0 ); >;

// Real-time lights baked into the lightmap (rBSP lumps 0x69, 0x7A, 0x36): each texel lists up to four world lights
// with their baked visibility, lit per pixel as the game's world shaders light their HardwareLight records. The sun
// stays s&box's shadowed directional light, as it is the game's shadow-mapped sun.
Texture2D g_tR2RealTimeLightIds < Attribute( "R2RealTimeLightIds" ); SrgbRead( false ); >;
Texture2D g_tR2RealTimeLightVisibility < Attribute( "R2RealTimeLightVisibility" ); SrgbRead( false ); >;
Texture2D g_tR2WorldLights < Attribute( "R2WorldLights" ); SrgbRead( false ); >;

// The game's sky term: a dominant sky direction whose length is how much sky is seen.
float SkyVisibility( float3 normal, float3 direction )
{
	float strength2 = dot( direction, direction );
	float facing = dot( normal, direction );
	return saturate( ( max( strength2, facing ) + facing ) * sqrt( strength2 ) * 0.5 );
}

// One world light reaching a point, diffuse: the world and model shaders' HardwareLight evaluation. Its falloff is its radius window (1 + linear x +
// quadratic xÂ², x its distance over its radius) or, flagged, inverse-square windowed to its radius; spots ramp
// linearly across their cone, squared by their exponent. Diffuse only: specular stays with s&box's lights.
float3 WorldLight( uint index, float3 positionWs, float3 normal )
{
	float4 position = g_tR2WorldLights.Load( int3( 0, index, 0 ) );
	float4 color = g_tR2WorldLights.Load( int3( 1, index, 0 ) );
	uint kind = (uint)color.w;
	if ( kind & 4 )
		return 0;
	float4 spot = g_tR2WorldLights.Load( int3( 2, index, 0 ) );
	float4 attenuation = g_tR2WorldLights.Load( int3( 3, index, 0 ) );
	float3 toLight = position.xyz - positionWs;
	float distance2 = dot( toLight, toLight );
	float3 l = toLight * rsqrt( max( distance2, 1e-6 ) );
	float falloff;
	if ( kind & 1 )
	{
		float window = max( 1.0 - ( attenuation.w * distance2 ) * ( attenuation.w * distance2 ), 0.0 );
		falloff = window * window / ( distance2 + 1.0 );
	}
	else
	{
		float x2 = saturate( max( distance2 * position.w * position.w, attenuation.w ) );
		falloff = 1.0 + attenuation.y * sqrt( x2 ) + attenuation.z * x2;
	}
	if ( kind & 2 )
	{
		float cone = saturate( spot.w + dot( spot.xyz, l ) );
		falloff *= lerp( cone, cone * cone, attenuation.x );
	}
	return color.rgb * max( falloff, 0.0 ) * saturate( dot( normal, l ) );
}

// The world shader's real-time light loop over a texel's (up to) four lights, resolved to world light indices when the
// map loads (65535 for none), each scaled by its baked visibility.
float3 RealTimeLights( float3 positionWs, float3 normal, float2 lightmapUv )
{
	uint width, height;
	g_tR2RealTimeLightIds.GetDimensions( width, height );
	if ( width <= 1 )
		return 0; // a page without real-time lights keeps the default texture
	int2 texel = int2( lightmapUv * float2( width, height ) );
	uint4 indices = (uint4)round( g_tR2RealTimeLightIds.Load( int3( texel, 0 ) ) * 65535.0 );
	float4 visibility = g_tR2RealTimeLightVisibility.SampleLevel( g_sLightmapSampler, lightmapUv, 0 );
	float3 total = 0;
	[unroll]
	for ( int slot = 0; slot < 4; slot++ )
	{
		if ( indices[slot] != 65535 )
			total += WorldLight( indices[slot], positionWs, normal ) * visibility[slot];
	}
	return total;
}

// ShadingModelStandard::Shade with the lightmap as the indirect diffuse in place of the probes' or ambient's. Zeroing the
// material's AO to drop those would also take away the sun's specular and the cubemap reflections, which the game's world
// shaders keep on lightmapped surfaces.
float4 ShadeLightmapped( PixelInput i, Material m, float3 indirect )
{
	m.WorldPositionWithOffset = i.vPositionWithOffsetWs;
	m.WorldPosition = i.vPositionWithOffsetWs + g_vHighPrecisionLightingOffsetWs.xyz;
	m.ScreenPosition = i.vPositionSs;
	m.GeometricNormal = i.vNormalWs.xyz;
	#if ( S_RENDER_BACKFACES )
		m.GeometricNormal *= i.face ? 1.0f : -1.0f;
	#endif
	#if !( S_RENDER_BACKFACES ) && !defined( SBOX_TURNS_BACK_FACES )
		if ( !i.face )
		{
			m.GeometricNormal = -m.GeometricNormal;
			if ( dot( m.Normal, m.GeometricNormal ) < 0.0 ) m.Normal = -m.Normal;
		}
	#endif

	#ifdef SBOX_PASS_SLANGH
		if ( !DepthNormals::WantsDepthNormals() )
	#endif
	Decals::Apply( m.WorldPosition, m );
	AdjustAlphaToCoverage( m );
	if ( DepthNormals::WantsDepthNormals() )
		return DepthNormals::Output( m.Normal, m.Roughness, m.Opacity );
	#ifdef FORWARD_NORMALS_KEEP
		ForwardNormalsKeep( m.Normal, m.Roughness );
	#endif

	LightingTerms_t lighting = InitLightingTerms();
	CombinerInput f = ShadingModelStandard::MaterialToCombinerInput( m );
	ComputeDirectLighting( lighting, f );
	CalculateIndirectLighting( lighting, f );
	lighting.vIndirectDiffuse = indirect;

	float3 diffuseAO = CalculateDiffuseAmbientOcclusion( f, lighting );
	lighting.vIndirectDiffuse *= diffuseAO;
	lighting.vDiffuse *= lerp( 1.0, diffuseAO, f.flAmbientOcclusionDirectDiffuse );
	float3 specularAO = CalculateSpecularAmbientOcclusion( f, lighting );
	lighting.vIndirectSpecular *= specularAO;
	lighting.vSpecular *= lerp( 1.0, specularAO, f.flAmbientOcclusionDirectSpecular );
	float4 color = float4( ( lighting.vDiffuse + lighting.vIndirectDiffuse ) * f.vDiffuseColor + f.vEmissive
		+ lighting.vSpecular + lighting.vIndirectSpecular, m.Opacity );

	if ( g_bWireframeMode )
		return g_vWireframeColor;
	if ( ToolsVis::WantsToolsVis() )
		return ShadingModelStandard::DoToolsVis( color, m, lighting );
	if ( g_bFogEnabled )
		color.rgb = Fog::Apply( m.WorldPosition, m.ScreenPosition.xy, color.rgb );
	return color;
}

float g_flUseColorAlpha < Default( 0.0 ); Range( 0.0, 1.0 ); >;
float g_flR2AlphaReference < Default( 0.5 ); Range( 0.0, 1.0 ); >;

// The material's CBufUberStatic, used as its shader set's features say (RespawnAssets.ApplyShaderFeatures).
float g_flR2Unlit < Default( 0.0 ); >;
float g_flR2Hidden < Default( 0.0 ); >;                            // atmosphere effect cards, left out (RespawnAssets.IsEffectCard)
float4 g_vR2AlbedoTint < Default4( 1.0, 1.0, 1.0, 1.0 ); >;        // c_albedoTint, c_opacity
float4 g_vR2EmissiveTint < Default4( 1.0, 1.0, 1.0, 1.0 ); >;      // c_emissiveTint, c_useAlphaModulateEmissive
float4 g_vR2AlphaEdgeFade < Default4( 0.0, 1.0, 1.0, 0.0 ); >;     // exponent, inner, outer, enabled
float3 g_vR2AlphaDistanceFade < Default3( 0.0, 1.0, 0.0 ); >;      // scale, bias, enabled
float4 g_vR2UvRotScale < Default4( 1.0, 0.0, 0.0, 1.0 ); >;        // c_uv1RotScaleX, c_uv1RotScaleY
float3 g_vR2UvTranslate < Default3( 0.0, 0.0, 0.0 ); >;            // c_uv1Translate, 1 when it's a scroll rate
float g_flR2Layered < Default( 0.0 ); >;
float g_flR2LayeredOpacity < Default( 0.0 ); >;
float g_flR2LayerBlendRamp < Default( 0.0 ); >;
float g_flR2VertexTint < Default( 0.0 ); >;

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	if ( g_flR2Hidden > 0.5 )
		discard;

	// The material's UV transform, scrolling with time for "Uv1at" shaders; the emissive texture keeps the mesh's UVs.
	float2 meshUv = i.vTextureCoords.xy;
	float2 uv = float2( dot( meshUv, g_vR2UvRotScale.xy ), dot( meshUv, g_vR2UvRotScale.zw ) )
		+ g_vR2UvTranslate.xy * ( g_vR2UvTranslate.z > 0.5 ? g_flTime : 1.0 );
	float4 color = Tex2DS( g_tColor, g_sSampler, uv );
	float2 xy = Tex2DS( g_tNormal, g_sSampler, uv ).rg * 2.0 - 1.0;
	float gloss = Tex2DS( g_tGloss, g_sSampler, uv ).r;
	float3 specular = Tex2DS( g_tSpecular, g_sSampler, uv ).rgb;

	// World meshes populate COLOR0 from rBSP vertex colors; props using SkinnedVertex lack COLOR0.
	#if S_LIGHTMAP
		float4 vertexColor = i.vR2VertexColor;
	#else
		float4 vertexColor = float4( 1.0, 1.0, 1.0, 0.0 );
	#endif

	// Two-layer surface blending (Lyr) and layered opacity reveal (Lyrtrans): sharpen vertex.a through the height mask.
	float layerWeight = 0.0;
	if ( g_flR2Layered > 0.5 || g_flR2LayeredOpacity > 0.5 )
	{
		float layerMask = Tex2DS( g_tLayerBlend, g_sSampler, uv ).r;
		layerWeight = saturate( ( g_flR2LayerBlendRamp + 1.0 ) * vertexColor.a + g_flR2LayerBlendRamp * ( layerMask - 1.0 ) );
	}
	if ( g_flR2Layered > 0.5 )
	{
		float3 color2 = Tex2DS( g_tColor2, g_sSampler, uv ).rgb;
		float2 xy2 = Tex2DS( g_tNormal2, g_sSampler, uv ).rg * 2.0 - 1.0;
		float gloss2 = Tex2DS( g_tGloss2, g_sSampler, uv ).r;
		float3 specular2 = Tex2DS( g_tSpecular2, g_sSampler, uv ).rgb;
		color.rgb = lerp( color.rgb, color2, layerWeight );
		xy = lerp( xy, xy2, layerWeight );
		gloss = lerp( gloss, gloss2, layerWeight );
		specular = lerp( specular, specular2, layerWeight );
	}
	color.rgb *= g_vR2AlbedoTint.rgb;
	if ( g_flR2VertexTint > 0.5 )
		color.rgb *= SrgbGammaToLinear( vertexColor.rgb );

	float occlusion = Tex2DS( g_tOcclusion, g_sSampler, uv ).r * Tex2DS( g_tCavity, g_sSampler, uv ).r;
	float3 emissive = Tex2DS( g_tEmissive, g_sSampler, meshUv ).rgb * g_vR2EmissiveTint.rgb;
	float opacity = ( g_flUseColorAlpha > 0.5 ? color.a : 1.0 ) * Tex2DS( g_tOpacity, g_sSampler, uv ).r * g_vR2AlbedoTint.a;
	if ( g_flR2LayeredOpacity > 0.5 )
		opacity *= 1.0 - layerWeight;

	// The uber shaders' alpha fades: by how edge-on the surface is seen, and by distance from the camera.
	float3 positionWs = i.vPositionWithOffsetWs.xyz;
	float3 fromCamera = positionWs - g_vCameraPositionWs;
	float cameraDistance = length( fromCamera );
	if ( g_vR2AlphaEdgeFade.w > 0.5 )
	{
		float edge = max( 1.0 - abs( dot( normalize( i.vNormalWs ), fromCamera / max( cameraDistance, 1e-4 ) ) ), 0.0 );
		opacity *= max( lerp( g_vR2AlphaEdgeFade.y, g_vR2AlphaEdgeFade.z, pow( edge, g_vR2AlphaEdgeFade.x ) ), 0.0 );
	}
	if ( g_vR2AlphaDistanceFade.z > 0.5 )
		opacity *= saturate( cameraDistance * g_vR2AlphaDistanceFade.x + g_vR2AlphaDistanceFade.y );
	// Emissive unaffected by alpha unless the material asks for it (c_useAlphaModulateEmissive).
	float emissiveAlpha = g_vR2EmissiveTint.w > 0.5 ? opacity : 1.0;

	#if S_ALPHA_TEST
		clip( opacity - g_flR2AlphaReference );
	#endif

	#if S_ADDITIVE
		// Godrays, glows and atmosphere cards: unlit, added to the frame, faded by the fog in front of them.
		float transmittance = g_bFogEnabled ? Fog::Transmittance( positionWs, i.vPositionSs.xy ) : 1.0;
		return float4( ( color.rgb * opacity + emissive * emissiveAlpha ) * transmittance, 1.0 );
	#endif

	if ( g_flR2Unlit > 0.5 )
	{
		// Unlit uber shaders (sky domes, vista and cloud cards): albedo and emissive as they are, fogged, premultiplied.
		float3 unlit = g_bFogEnabled ? Fog::Apply( positionWs, i.vPositionSs.xy, color.rgb ) : color.rgb;
		#if S_TRANSLUCENT
			return float4( unlit * opacity + emissive * emissiveAlpha, opacity );
		#else
			return float4( unlit + emissive, 1.0 );
		#endif
	}

	// Specular/gloss to metal/roughness: a spec/gloss metal has bright specular over a dark albedo. Requiring both
	// keeps moderately shiny dielectrics (foliage, paint) out of the metal path.
	float albedoLuminance = dot( color.rgb, float3( 0.2126, 0.7152, 0.0722 ) );
	float metalness = saturate( ( max( specular.r, max( specular.g, specular.b ) ) - 0.25 ) / 0.35 ) * saturate( 1.5 - 3.0 * albedoLuminance );

	Material m = Material::Init();
	m.Albedo = lerp( color.rgb, specular, metalness );
	m.Normal = TransformNormal( float3( xy, sqrt( saturate( 1.0 - dot( xy, xy ) ) ) ), i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
	m.Roughness = saturate( 1.0 - gloss );
	m.Metalness = metalness;
	m.AmbientOcclusion = occlusion;
	m.Emission = emissive;

	#if S_LIGHTMAP
		float4 baked = Tex2DS( g_tLightmapColor, g_sLightmapSampler, i.vR2LightmapUv );
		float3 direction = Tex2DS( g_tLightmapDirection, g_sLightmapSampler, i.vR2LightmapUv ).rgb * 2.007874 - 1.0;
		float3 indirect = baked.rgb * ( baked.a * 3.984375 + 0.015625 ) * saturate( dot( m.Normal, normalize( i.vNormalWs ) ) )
			+ g_vSkyLightColor * SkyVisibility( m.Normal, direction );
		float3 lightingWs = positionWs + g_vHighPrecisionLightingOffsetWs.xyz;
		m.Emission += m.Albedo * ( 1.0 - metalness ) * RealTimeLights( lightingWs, m.Normal, i.vR2LightmapUv ) * g_flLightmapScale;
	#endif
	m.Opacity = opacity;
	m.Transmission = 0;
	m.TextureCoords = uv;

	#if S_LIGHTMAP
		// The baked lighting replaces the engine's ambient term; the sun stays a dynamic light.
		float4 shaded = ShadeLightmapped( i, m, indirect * g_flLightmapScale );
	#else
		float4 shaded = ShadingModelStandard::Shade( i, m );
	#endif
	#if S_TRANSLUCENT
		shaded.rgb *= shaded.a;
	#endif
	return shaded;
}
#endif
