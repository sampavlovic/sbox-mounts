HEADER
{
	Description = "Fox Engine (MGSV) model: base colour, DXT5nm normal map, SRM (specular/roughness/metalness)";
}

FEATURES
{
	#include "common/features.hlsl"
	Feature( F_ALPHA_TEST, 0..1, "Rendering" );
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}

COMMON
{
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

VS
{
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput v )
	{
		return FinalizeVertex( ProcessVertex( v ) );
	}
}

PS
{
	#include "common/pixel.hlsl"

	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );

	SamplerState g_sSampler < Filter( Anisotropic ); AddressU( WRAP ); AddressV( WRAP ); >;

	CreateInputTexture2D( Color, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1.0, 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor < Channel( RGBA, Box( Color ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

	// Fox *_nrm: X in alpha, Y in green (Y+ points up the texture), R/B unused
	CreateInputTexture2D( Normal, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 0.5, 0.5 ) );
	Texture2D g_tNormal < Channel( RGBA, Box( Normal ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

	// Fox *_srm: R specular, G roughness, B metalness
	CreateInputTexture2D( Srm, Linear, 8, "None", "_srm", ",0/,0/0", Default4( 0.5, 0.8, 0.0, 1.0 ) );
	Texture2D g_tSrm < Channel( RGBA, Box( Srm ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float2 uv = i.vTextureCoords.xy;
		float4 color = Tex2DS( g_tColor, g_sSampler, uv );
		float4 normal = Tex2DS( g_tNormal, g_sSampler, uv );
		float3 srm = Tex2DS( g_tSrm, g_sSampler, uv ).rgb;

		// TransformNormal treats Y+ as down the texture, Fox is Y+ up, so negate
		float2 xy = float2( normal.a, normal.g ) * 2.0 - 1.0;
		float3 normalTs = float3( xy.x, -xy.y, sqrt( saturate( 1.0 - dot( xy, xy ) ) ) );

		Material m = Material::Init();
		m.Albedo = color.rgb;
		m.Normal = TransformNormal( normalTs, i.vNormalWs, i.vTangentUWs, i.vTangentVWs );
		m.Roughness = srm.g;
		m.Metalness = srm.b;
		m.AmbientOcclusion = 1;
		m.Opacity = color.a;
		m.Transmission = 0;
		m.TextureCoords = uv;

		return ShadingModelStandard::Shade( i, m );
	}
}
