using Sandbox.Mounting;
using System;

namespace HedgehogEngine;

/// <summary>
/// .material: { shader*, subShader*, texset*, textures*, u8 alphaThreshold, u8 noCulling, u8 additive, u8,
/// u8 parameterCount, u8, u8, u8 textureCount, parameters* }. Version 3 stores its texture records inline,
/// version 2 names separate .texture files and version 1 names a .texset that lists them.
/// </summary>
public class MaterialLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	// Shader families, matched by shader-list name prefix, decide how textures map onto PBR inputs. Anything else
	// (Common_, FallOff_...) is plain diffuse/gloss/normal. Must agree with F_TYPE in hedgehog.shader.
	static readonly (string Prefix, int Type)[] Types =
	[
		("Blend_", 1), ("BlbBlend_", 1),
		("ChrSkin_", 2),
		("ChrEye", 3),
		("IgnoreLight", 4), ("EnmIgnore_", 4), ("ChrSkinIgnore_", 4), ("Cloud_", 4), ("EnmCloud_", 4), ("IndirectNoLight_", 4),
		("Luminescence", 5), ("BlbLuminescence_", 5), ("Lava_", 5),
		("EnmEmission_", 8), ("TimeEaterEmission_", 8),
		("Metal", 9), ("Ring_", 9), ("EnmMetal_", 9), ("TimeEaterMetal_", 9),
		("Water_", 10),
		("Sky", 11),
	];

	static readonly Dictionary<string, string> Parameters = new( StringComparer.OrdinalIgnoreCase )
	{
		["diffuse"] = "g_vDiffuse",
		["ambient"] = "g_vAmbient",
		["emissive"] = "g_vEmissive",
		["power_gloss_level"] = "g_vPowerGlossLevel",
		["opacity_reflection_refraction_spectype"] = "g_vOpacityReflection",
		["mrgChrEmissionParam"] = "g_vChrEmissionParam",
		["g_EmissionParam"] = "g_vEmissionParam",
		["g_WaterParam"] = "g_vWaterParam",
		["g_SonicSkinFalloffParam"] = "g_vFalloffParam",
		["g_SonicEyeHighLightPosition"] = "g_vEyeHighLightPosition",
		["g_SonicEyeHighLightColor"] = "g_vEyeHighLightColor",
	};

	protected override object Load() => Create( Host, archive, file, Path, 0, null );

	/// <summary>
	/// The material as a submesh in <paramref name="slot"/> draws it (the slot, not the material, decides blending),
	/// lit by a GI atlas page when it's terrain. Every variant is built straight from the shader, never copied from a
	/// vmat or another material: copies only picked up their features and GI once a shader recompile reloaded them.
	/// </summary>
	internal static Material Create( GenerationsMount host, Archive archive, string file, string name, int slot, GenerationsMount.GI gi )
	{
		var m = new Mirage( archive.Read( file ) );
		int r = m.Root;
		var shader = m.Str( m.Ptr( r ) );
		var textures = new Dictionary<string, Texture>();
		foreach ( var (texture, unit) in Textures( host, archive, m ) )
		{
			int index = 0;
			while ( textures.ContainsKey( $"{unit}{index}" ) ) index++;
			textures[$"{unit}{index}"] = host.LoadTexture( archive, texture );
		}

		// Shaders only read an opacity texture when their name asks for one (e.g. Common_da).
		int underscore = shader.IndexOf( '_' );
		if ( underscore < 0 || shader.IndexOf( 'a', underscore ) < 0 )
			textures.Remove( "opacity0" );

		// Features first: each one reloads the material's static combos.
		var material = Material.Create( name, "shaders/hedgehog.shader", anonymous: false );
		material.SetFeature( "F_TYPE", Types.FirstOrDefault( t => shader.StartsWith( t.Prefix, StringComparison.Ordinal ) ).Type );
		material.SetFeature( "F_GI", gi is null ? 0 : 1 );
		material.SetFeature( "F_SPECULAR_TEXTURE", textures.GetValueOrDefault( "specular0" ) is null ? 0 : 1 );
		material.SetFeature( "F_GLOSS_TEXTURE", textures.GetValueOrDefault( "gloss0" ) is null ? 0 : 1 );
		material.SetFeature( "F_OPACITY_TEXTURE", textures.GetValueOrDefault( "opacity0" ) is null ? 0 : 1 );
		material.SetFeature( "F_RENDER_BACKFACES", m.Data[r + 17] != 0 ? 1 : 0 );
		material.SetFeature( "F_TRANSLUCENT", m.Data[r + 18] != 0 || slot is 1 or 3 ? 1 : 0 );
		material.SetFeature( "F_ADDITIVE_BLEND", m.Data[r + 18] != 0 ? 1 : 0 );
		material.SetFeature( "F_ALPHA_TEST", slot == 2 ? 1 : 0 );

		material.Set( "g_flAlphaTestReference", m.Data[r + 16] / 255f );
		// Emission shaders (EnmEmission_dsnl, Luminescence...) keep their glow mask in the displacement unit; without one the
		// whole diffuse glows (EnmEmission_d: the Spinner's lamp, the Gun Hunter's mark).
		material.Set( "g_flHasEmissionMap", textures.GetValueOrDefault( "displacement0" ) is not null ? 1f : 0f );
		// Which of HedgehogCharacter's two eye UV offsets this material follows (sonic_gm_eyeL / sonic_gm_eyeR...).
		material.Set( "g_flEyeSide", System.IO.Path.GetFileNameWithoutExtension( file ).EndsWith( "eyeR", StringComparison.OrdinalIgnoreCase ) ? 1f : 0f );
		if ( gi is not null )
		{
			material.Set( "g_tGI", gi.Page );
			material.Attributes.Set( "UsesBakedLightingFromProbe", false ); // the shader lights it from the GI and the baked sun
		}

		int parameters = m.Ptr( r + 24 );
		for ( int i = 0; i < m.Data[r + 20]; i++ )
		{
			int p = m.Ptr( parameters + i * 4 );
			if ( Parameters.TryGetValue( m.Str( m.Ptr( p + 4 ) ), out var attribute ) )
				material.Set( attribute, m.Vec4( m.Ptr( p + 8 ) ) );
		}

		// Every slot the shader samples gets a texture: the first unit that loaded, else a neutral default. A material
		// built from the shader has no compiled defaults, so an unbound slot (no normal map, or one that's missing)
		// would read whatever the renderer falls back to.
		void Bind( string attribute, Texture fallback, params string[] units ) =>
			material.Set( attribute, units.Select( textures.GetValueOrDefault ).FirstOrDefault( t => t is not null ) ?? fallback );
		var white = Solid( ref MaterialLoader.white, "white", 255, 255, 255, 255 );
		var flat = Solid( ref flatNormal, "flat_normal", 128, 128, 255, 255 ); // x lives in alpha, see DecodeNormalMap
		Bind( "g_tDiffuse", white, "diffuse0" );
		Bind( "g_tSpecular", white, "specular0" );
		Bind( "g_tGloss", white, "gloss0" );
		Bind( "g_tNormal", flat, "normal0" );
		Bind( "g_tOpacity", white, "opacity0" );
		Bind( "g_tDisplacement", white, "displacement0" );
		// A missing second layer repeats the first, so blending into it is a no-op.
		Bind( "g_tDiffuse2", white, "diffuse1", "diffuse0" );
		Bind( "g_tSpecular2", white, "specular1", "specular0" );
		Bind( "g_tGloss2", white, "gloss1", "gloss0" );
		Bind( "g_tNormal2", flat, "normal1", "normal0" );
		return material;
	}

	// Named, like the GI pages, so a hedgehog.shader reload re-resolves them instead of swapping in the error texture.
	static Texture white, flatNormal;
	static Texture Solid( ref Texture cache, string name, byte r, byte g, byte b, byte a ) => cache is { IsValid: true } ? cache
		: cache = Texture.Create( 1, 1 ).WithName( $"hedgehog/{name}" ).WithData( new byte[] { r, g, b, a } ).Finish();

	/// <summary>(texture name, unit) pairs, wherever this material version keeps them.</summary>
	static IEnumerable<(string Name, string Unit)> Textures( GenerationsMount host, Archive archive, Mirage m )
	{
		int r = m.Root, count = m.Data[r + 23];
		if ( m.Version >= 3 )
		{
			for ( int i = 0; i < count; i++ )
				yield return Record( m, m.Ptr( m.Ptr( r + 12 ) + i * 4 ) );
			yield break;
		}

		var names = new List<string>();
		if ( m.Version == 2 )
		{
			for ( int i = 0; i < count; i++ )
				names.Add( m.Str( m.Ptr( m.Ptr( r + 12 ) + i * 4 ) ) );
		}
		else if ( host.Read( archive, m.Str( m.Ptr( r + 8 ) ) + ".texset" ) is { } texset )
		{
			var t = new Mirage( texset );
			for ( int i = 0; i < t.I32( t.Root ); i++ )
				names.Add( t.Str( t.Ptr( t.Ptr( t.Root + 4 ) + i * 4 ) ) );
		}

		foreach ( var name in names )
		{
			if ( host.Read( archive, name + ".texture" ) is { } data )
			{
				var t = new Mirage( data );
				yield return Record( t, t.Root );
			}
		}
	}

	// Texture record: { picture name*, u32 flags, unit name* }.
	static (string, string) Record( Mirage m, int at ) => (m.Str( m.Ptr( at ) ), m.Str( m.Ptr( at + 8 ) ));
}
