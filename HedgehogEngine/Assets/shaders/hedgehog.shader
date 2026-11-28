// Hedgehog Engine (Sonic Generations) materials on s&box's standard lighting.
// Each F_TYPE mirrors one family of the game's shader-list (Common_*, ChrSkin_*, IgnoreLight_*...);
// the per-family math follows the material breakdown in GenerationsRaytracing by Skyth.
HEADER
{
	Description = "Hedgehog Engine material";
}
FEATURES
{
	#include "common/features.hlsl"
	Feature( F_ALPHA_TEST, 0..1, "Transparency" );
	Feature( F_TRANSLUCENT, 0..1, "Transparency" );
	FeatureRule( Requires1( F_ADDITIVE_BLEND, F_TRANSLUCENT ), "Requires translucency" );
	Feature( F_TYPE, 0..11( 0="Common", 1="Blend", 2="Chr Skin", 3="Chr Eye", 4="Ignore Light", 5="Luminescence", 6="Falloff", 7="Ring", 8="Enemy Emission", 9="Metal", 10="Water", 11="Sky" ), "Hedgehog" );
	Feature( F_GI, 0..1, "Hedgehog" );
	Feature( F_SPECULAR_TEXTURE, 0..1, "Hedgehog" );
	Feature( F_GLOSS_TEXTURE, 0..1, "Hedgehog" );
	Feature( F_OPACITY_TEXTURE, 0..1, "Hedgehog" );
}
MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}
COMMON
{
	#define CUSTOM_MATERIAL_INPUTS
	StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
	// Per-material ints as specialization constants: one compiled combo, the driver folds away the other paths.
	StaticCombo( S_TYPE, F_TYPE, Sys( ALL ), ShaderConstant() );
	#include "common/shared.hlsl"

	#define TYPE_SKY 11
	#define SKY_RADIUS 120000.0 // inches; Generations' domes are ~3 km across
	float g_flSkyFollowY < Attribute( "HedgehogSkyFollowY" ); Default( 1.0 ); >;
	float g_flSkyIntensity < Attribute( "HedgehogSkyIntensity" ); Default( 1.0 ); >; // m_skyIntensityScale
}
struct VertexInput
{
	#include "common/vertexinput.hlsl"
	float4 vColor : COLOR0 < Semantic( Color ); >;
};
struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float4 vColor : COLOR0;
};
VS
{
	#include "common/vertex.hlsl"
	PixelInput MainVs( VertexInput v )
	{
		PixelInput i = ProcessVertex( v );
		i.vColor = v.vColor;
		i.vTextureCoords.zw = v.vTexCoord2; // terrain GI atlas coordinates

		// Sky domes follow the camera like the game draws them, scaled past the stage as sky.shader scales its box. Up and
		// down they follow only m_skyFollowUpRatioY of it: ghz200's is 0, so its painted sea horizon holds still.
		if ( S_TYPE == TYPE_SKY )
		{
			float3 anchor = float3( g_vCameraPositionWs.xy, g_vCameraPositionWs.z * g_flSkyFollowY );
			float3 positionWs = anchor + v.vPositionOs.xyz * ( ( g_flNearPlane + g_flFarPlane ) / SKY_RADIUS );
			i.vPositionWs = positionWs; // FinalizeVertex makes it camera-relative
			i.vPositionPs = Position3WsToPs( positionWs );
		}
		return FinalizeVertex( i );
	}
}
PS
{
	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
	StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
	StaticCombo( S_ADDITIVE_BLEND, F_ADDITIVE_BLEND, Sys( ALL ) );
	StaticCombo( S_GI, F_GI, Sys( ALL ), ShaderConstant() );
	StaticCombo( S_SPECULAR_TEXTURE, F_SPECULAR_TEXTURE, Sys( ALL ), ShaderConstant() );
	StaticCombo( S_GLOSS_TEXTURE, F_GLOSS_TEXTURE, Sys( ALL ), ShaderConstant() );
	StaticCombo( S_OPACITY_TEXTURE, F_OPACITY_TEXTURE, Sys( ALL ), ShaderConstant() );
	#include "common/pixel.hlsl"
	BoolAttribute( renderbackfaces, F_RENDER_BACKFACES != 0 );
	SamplerState g_sWrap < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
	SamplerState g_sGI < Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	CreateInputTexture2D( Diffuse, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Specular, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Gloss, Linear, 8, "None", "_mask", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Normal, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
	CreateInputTexture2D( Reflection, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( Opacity, Linear, 8, "None", "_mask", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Displacement, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( GI, Linear, 8, "None", "_mask", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	Texture2D g_tDiffuse < Channel( RGBA, Box( Diffuse ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tDiffuse2 < Channel( RGBA, Box( Diffuse ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tSpecular < Channel( RGBA, Box( Specular ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tSpecular2 < Channel( RGBA, Box( Specular ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tGloss < Channel( RGBA, Box( Gloss ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
	Texture2D g_tGloss2 < Channel( RGBA, Box( Gloss ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
	Texture2D g_tNormal < Channel( RGBA, Box( Normal ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
	Texture2D g_tNormal2 < Channel( RGBA, Box( Normal ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
	Texture2D g_tReflection < Channel( RGBA, Box( Reflection ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tOpacity < Channel( RGBA, Box( Opacity ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
	Texture2D g_tDisplacement < Channel( RGBA, Box( Displacement ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
	Texture2D g_tGI < Channel( RGBA, Box( GI ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

	float4 g_vDiffuse < Default4( 1, 1, 1, 1 ); >;
	float4 g_vAmbient < Default4( 1, 1, 1, 0 ); >;
	float4 g_vSpecular < Default4( 0.9, 0.9, 0.9, 0 ); >;
	float4 g_vEmissive < Default4( 0, 0, 0, 0 ); >;
	float4 g_vPowerGlossLevel < Default4( 50, 0.1, 0.01, 0 ); >;
	float4 g_vOpacityReflection < Default4( 1, 0, 0, 0 ); >;
	float4 g_vLuminanceRange < Default4( 0, 0, 0, 0 ); >;
	float4 g_vFalloffParam < Default4( 0, 0, 0, 0 ); >;
	float4 g_vChrEmissionParam < Default4( 0, 0, 0, 0 ); >;
	float4 g_vEmissionParam < Default4( 0, 0, 0, 1 ); >;
	float g_flHasEmissionMap < Default( 0 ); >;
	float4 g_vWaterParam < Default4( 1, 0.5, 0, 8 ); >;
	float4 g_vEyeHighLightColor < Default4( 1, 1, 1, 0 ); >;
	float4 g_vEyeHighLightPosition < Default4( 0, 0, 0, 0 ); >; // head bone space, metres, Hedgehog axes
	float g_flEyeSide < Default( 0 ); >; // 0 left eye, 1 right eye: which half of HedgehogEyeOffset this material reads
	float4 g_vUvOffset < Default4( 0, 0, 0, 0 ); >; // xy: the material's .uv-anim scroll, set each frame by MaterialAnimator

	// Per character, from HedgehogCharacter: the head bone's world transform (the eye highlight hangs off it), the eyes'
	// UV offsets from the current motion's .uv-anim (left xy, right zw), and the scene's rim light for skin falloff.
	float3 g_vHeadPositionWs < Attribute( "HedgehogHeadPosition" ); Default3( 0, 0, 0 ); >;
	float3 g_vHeadAxisX < Attribute( "HedgehogHeadAxisX" ); Default3( 1, 0, 0 ); >;
	float3 g_vHeadAxisY < Attribute( "HedgehogHeadAxisY" ); Default3( 0, 1, 0 ); >;
	float3 g_vHeadAxisZ < Attribute( "HedgehogHeadAxisZ" ); Default3( 0, 0, 1 ); >;
	float g_flHasHead < Attribute( "HedgehogHasHead" ); Default( 0 ); >;
	float4 g_vEyeOffset < Attribute( "HedgehogEyeOffset" ); Default4( 0, 0, 0, 0 ); >;
	// ponytail: the game feeds rim light from its scene lighting; one tunable colour stands in for it.
	float3 g_vRimLight < Attribute( "HedgehogRimLight" ); Default3( 0.35, 0.38, 0.45 ); >;
	float g_flFade < Attribute( "HedgehogFade" ); Default( 1.0 ); >; // 1 shown, 0 gone (characters fading out on death)

	#define SUN_BAKE_INDEX 0 // StageLoader.SunIndex

	#define TYPE_BLEND 1
	#define TYPE_CHR_SKIN 2
	#define TYPE_CHR_EYE 3
	#define TYPE_IGNORE_LIGHT 4
	#define TYPE_LUMINESCENCE 5
	#define TYPE_FALLOFF 6
	#define TYPE_RING 7
	#define TYPE_ENM_EMISSION 8
	#define TYPE_METAL 9
	#define TYPE_WATER 10

	// Normal maps are DXT5nm-style: x lives in alpha (x *= w also passes plain RGB maps whose alpha is 1).
	float3 DecodeNormalMap( float4 value )
	{
		value.x *= value.w;
		float2 xy = value.xy * 2 - 1;
		return float3( xy, sqrt( abs( 1 - dot( xy, xy ) ) ) );
	}

	float3 Fresnel( float f0, float cosTheta )
	{
		return lerp( f0, 1.0, pow( saturate( 1.0 - cosTheta ), 5.0 ) );
	}

	// Generations' 2D reflection maps are dual paraboloids laid side by side, looked up in its Y-up world space.
	float2 EnvMapTexCoord( float3 eye, float3 normalWs )
	{
		float3 r = reflect( -eye, normalWs );
		r = float3( r.y, r.z, r.x ); // s&box (Z-up) to Hedgehog (Y-up)
		float3 v = r.z >= 0 ? float3( -r.x, -r.y, r.z ) : float3( r.x, -r.y, -r.z );
		float side = r.z >= 0 ? 0.5 : 0;
		return float2( ( v.x / ( v.z + 1 ) + 1 ) * 0.25 + side, ( v.y / ( v.z + 1 ) + 1 ) * 0.5 );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		// Screen-door fade: opaque materials can't blend, so pixels drop out in a fine dither as it falls.
		if ( g_flFade < 1 )
			clip( g_flFade - frac( 52.9829189 * frac( dot( i.vPositionSs.xy, float2( 0.06711056, 0.00583715 ) ) ) ) );

		int type = S_TYPE;
		float2 uv = i.vTextureCoords.xy + g_vUvOffset.xy;
		if ( type == TYPE_CHR_EYE ) uv += g_flEyeSide > 0.5 ? g_vEyeOffset.zw : g_vEyeOffset.xy;
		float3 eye = -normalize( i.vPositionWithOffsetWs );
		float4 vertexColor = i.vColor;
		bool hasSpecular = S_SPECULAR_TEXTURE != 0;
		bool hasGloss = S_GLOSS_TEXTURE != 0;
		bool hasOpacity = S_OPACITY_TEXTURE != 0;

		// Water scrolls its decal and its two normal layers vertically.
		float2 scroll = type == TYPE_WATER ? g_vWaterParam.xy * g_flTime * 0.08 : 0;
		float2 uv1 = uv + float2( 0, scroll.x );
		float2 uv2 = uv + float2( 0, scroll.y );

		float4 diffuse = g_tDiffuse.Sample( g_sWrap, uv1 );
		float4 specularMap = g_tSpecular.Sample( g_sWrap, uv );
		float4 glossMap = g_tGloss.Sample( g_sWrap, uv );
		float4 normalMap = g_tNormal.Sample( g_sWrap, uv1 );
		float3 displacement = g_tDisplacement.Sample( g_sWrap, uv ).rgb;
		float opacity = g_tOpacity.Sample( g_sWrap, uv ).x;

		// Sky layers are unlit: diffuse times vertex colour, never fogged or shaded.
		if ( type == TYPE_SKY )
		{
			float4 sky = g_tDiffuse.Sample( g_sWrap, uv ) * vertexColor;
			return float4( sky.rgb * g_flSkyIntensity, sky.a * ( hasOpacity ? g_tOpacity.Sample( g_sWrap, uv ).x : 1 ) );
		}

		if ( type == TYPE_BLEND )
		{
			// The second layer fades in by the opacity map, or vertex red without one.
			float blend = hasOpacity ? opacity : vertexColor.x;
			diffuse = lerp( diffuse, g_tDiffuse2.Sample( g_sWrap, uv ), blend );
			specularMap = lerp( specularMap, g_tSpecular2.Sample( g_sWrap, uv ), blend );
			glossMap = lerp( glossMap, g_tGloss2.Sample( g_sWrap, uv ), blend );
			normalMap = lerp( normalMap, g_tNormal2.Sample( g_sWrap, uv ), blend );
			vertexColor = 1;
			opacity = 1;
		}

		float3 albedo = g_vDiffuse.rgb * diffuse.rgb;
		float alpha = g_vOpacityReflection.x * diffuse.a; // the diffuse parameter's alpha is always 0
		if ( type != TYPE_RING )
		{
			albedo *= vertexColor.rgb;
			if ( type != TYPE_CHR_EYE ) alpha *= vertexColor.a; // eyes keep a specular mask in vertex alpha, not opacity
		}
		if ( hasOpacity ) alpha *= opacity;
		#if ( S_ALPHA_TEST )
			clip( alpha - g_flAlphaTestReference ); // up front, so the depth prepass cuts the same holes as the colour pass
		#endif

		float3 specular = g_vSpecular.rgb;
		float3 specularTint = 1;
		float specularGloss = g_vPowerGlossLevel.y * 500;
		float specularLevel = g_vPowerGlossLevel.z * 5;
		float fresnel = 0.4;
		float3 normalTs = DecodeNormalMap( normalMap );

		if ( type == TYPE_CHR_EYE )
		{
			// Eyes pack two normals (iris in xy, cornea in zw) and gloss/specular masks in the gloss map.
			normalTs = DecodeNormalMap( float4( normalMap.zw, 0, 1 ) );
			specular *= glossMap.y * vertexColor.a;
			specularGloss *= glossMap.y;
			fresnel = 0.3;
		}
		else
		{
			if ( hasSpecular )
				specularTint = specularMap.rgb * ( type == TYPE_RING ? 1 : vertexColor.rgb );
			if ( hasGloss )
			{
				specular *= glossMap.x;
				specularGloss *= glossMap.x;
			}
			else if ( !hasSpecular )
			{
				specular = 0;
			}
			if ( type == TYPE_CHR_SKIN || type == TYPE_ENM_EMISSION || type == TYPE_RING ) fresnel = 0.3;
		}

		if ( type == TYPE_WATER )
			normalTs = normalize( ( normalTs + DecodeNormalMap( g_tNormal2.Sample( g_sWrap, uv2 ) ) ) * 0.5 );

		float3 normalWs = TransformNormal( normalTs, i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
		float3 geometricNormalWs = i.vNormalWs;
		#if ( S_RENDER_BACKFACES )
			// Two-sided cards light their back faces from the side the camera sees.
			normalWs *= i.face ? 1 : -1;
			geometricNormalWs *= i.face ? 1 : -1;
		#endif
		float cosTheta = saturate( dot( normalWs, eye ) );
		float3 emission = 0;

		if ( type == TYPE_CHR_EYE && g_flHasHead > 0 )
		{
			// The eye's painted catch light: a point fixed to the head, specular on the iris normal (xy of the normal map).
			float3 offset = g_vEyeHighLightPosition.zxy * 39.37; // Hedgehog (x, y, z) metres -> s&box (z, x, y) inches
			float3 highlightWs = g_vHeadPositionWs + g_vHeadAxisX * offset.x + g_vHeadAxisY * offset.y + g_vHeadAxisZ * offset.z;
			float3 toSurface = normalize( i.vPositionWithOffsetWs + g_vCameraPositionWs - highlightWs );
			float3 halfway = normalize( eye + toSurface );
			float3 irisNormal = TransformNormal( DecodeNormalMap( float4( normalMap.xy, 0, 1 ) ), i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
			float highlight = pow( saturate( dot( irisNormal, halfway ) ), clamp( g_vPowerGlossLevel.y * 500 * glossMap.x, 1, 1024 ) );
			highlight *= specularLevel * glossMap.x * Fresnel( 0.3, saturate( dot( i.vNormalWs, eye ) ) ).x;
			emission += highlight * g_vEyeHighLightColor.rgb;
		}

		if ( type == TYPE_ENM_EMISSION || type == TYPE_LUMINESCENCE )
		{
			// Self-lit: the glow mask (displacement unit), or the whole diffuse when there's none.
			emission += ( g_flHasEmissionMap > 0 ? displacement : diffuse.rgb ) * vertexColor.rgb;
		}

		if ( type == TYPE_CHR_SKIN )
		{
			// Skin falloff: a view-dependent rim (power z, scale y, base x) tinted by the falloff map, lit by the rim light.
			float falloff = pow( 1 - cosTheta, g_vFalloffParam.z ) * g_vFalloffParam.y + g_vFalloffParam.x;
			emission += falloff * displacement * vertexColor.rgb * g_vRimLight;
		}

		// Baked terrain lighting: sqrt( indirect irradiance ) in RGB, the sun's baked shadow in alpha.
		bool baked = S_GI != 0;
        float4 gi = baked ? g_tGI.Sample(g_sGI, i.vTextureCoords.zw) : 0;
        emission += albedo * gi.rgb * gi.rgb * gi.rgb;

		Material m = Material::Init( i.vPositionWithOffsetWs, i.vPositionSs );
		if ( baked )
		{
			// Stage lights are all baked, so the engine never applies the sun to terrain; shade it here like the game:
			// Lambert plus Blinn-Phong, shadowed by the bake and by the realtime map, which only holds dynamic casters.
			Light sun;
			sun.Init( m.WorldPosition, BakedIndexedLightConstantByIndex( SUN_BAKE_INDEX ), i.vPositionSs, geometricNormalWs );
			float nDotL = saturate( dot( normalWs, sun.Direction ) );
			float3 h = normalize( sun.Direction + eye );
			float3 highlight = specular * specularTint * specularLevel * Fresnel( fresnel, saturate( dot( h, eye ) ) )
				* pow( saturate( dot( normalWs, h ) ), max( specularGloss, 1 ) ) * ( nDotL > 0 );
			float3 directLight = sun.Color * gi.a  * sun.Visibility * ( albedo * nDotL + highlight );
			
			// fuck it
			if( S_MODE_DEPTH == 0 )
			{
				float3 ambientLight = emission;
				ambientLight *= ScreenSpaceAmbientOcclusion::Sample( m.ScreenPosition );

				float3 finalColor = ambientLight + directLight;
				finalColor = Fog::Apply( m.WorldPosition, finalColor );
				return float4( finalColor, alpha );
			}
			else
				emission += directLight;
		}
		m.Albedo = albedo;
		m.Normal = normalWs;
		m.GeometricNormal = geometricNormalWs;
		m.Emission = emission;
		m.Opacity = saturate( alpha );
		
		// s&box has no specular level, so the game's specular strength only sharpens the highlight;
		// a custom Blinn-Phong pass would match intensities exactly.
		float strength = saturate( dot( specular * specularTint, 1.0 / 3.0 ) * specularLevel );
		m.Roughness = lerp( 1, 1 - pow( max( specularGloss, 1 ), 0.2 ) * 0.25, strength );
		if ( type == TYPE_METAL )
		{
			//m.Albedo = specular * specularTint;
			m.Metalness = 1;
		}
		if( type == TYPE_RING )
		{
			m.Metalness = 1;
			m.Roughness = 0.1;
		}
		if ( type == TYPE_WATER ) m.Roughness = 0.05;
		// With baked GI, AO 0 drops s&box's ambient (the bake already has it) but keeps direct lights, like GoldSrc lightmaps.
		m.AmbientOcclusion = baked ? 0 : 1;
		m.WorldTangentU = i.vTangentUWs;
		m.WorldTangentV = i.vTangentVWs;
		m.TextureCoords = uv;
		return ShadingModelStandard::Shade( i, m );
	}
}
