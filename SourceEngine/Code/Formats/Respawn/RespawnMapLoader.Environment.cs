using System;
using System.Buffers.Binary;
using Sandbox.Rendering;

namespace Source1;

/// <summary>
/// A map's lighting for everything without baked lighting of its own, and its reflections: native light probe volumes
/// sampled from the map's light probes, and environment maps from its cubemaps.
/// </summary>
partial class RespawnMapLoader
{
	/// <summary>
	/// Turns a probe's light slot into the world light it means, or -1 for lights that aren't the probes' to light (the sun
	/// stays s&amp;box's shadowed directional light). Probes count world lights without the sky-ambient ones, so on maps whose
	/// sky light comes first, slot n is world light n + 1.
	/// </summary>
	private static Func<int, int> ProbeLightResolver( RespawnBsp.WorldLight[] worldLights )
	{
		var listed = Enumerable.Range( 0, worldLights.Length ).Where( i => worldLights[i].Type != RespawnBsp.SkyAmbientLight ).ToArray();
		return slot => (uint)slot < listed.Length && worldLights[listed[slot]].Type is RespawnBsp.PointLight or RespawnBsp.SpotLight ? listed[slot] : -1;
	}

	private const int ProbeBrick = 2048, ProbeCells = 8, ProbeHashCell = 256, ProbeSize = 48;

	// Source's ambient cube order, as BspProbeTextureData takes it: +X, -X, +Y, -Y, +Z, -Z.
	private static readonly Vector3[] CubeAxes = [new( 1, 0, 0 ), new( -1, 0, 0 ), new( 0, 1, 0 ), new( 0, -1, 0 ), new( 0, 0, 1 ), new( 0, 0, -1 )];

	/// <summary>
	/// Native light probe volumes for whatever has no lighting of its own (dynamic props, characters): 2048-unit bricks
	/// wherever the map has probes, each an 8x8x8 grid taking the probe of its nearest sample point (the game looks probes up
	/// by Voronoi cell), lit as the model shaders light a probe: bounce SH, the sky, and its static lights, all folded into
	/// an ambient cube, with the probe's sun visibility for the sun.
	/// </summary>
	private void BuildLightProbeVolumes( RespawnBsp bsp, GameObject world, Vector3 skyColor, RespawnBsp.WorldLight[] worldLights, Func<Vector3, bool> keep )
	{
		var probes = bsp.LightProbes();
		var refs = bsp.LightProbeRefs().Where( r => keep( r.Position ) && (long)r.Probe * ProbeSize + ProbeSize <= probes.Length ).ToArray();
		if ( refs.Length == 0 )
			return;
		var resolve = ProbeLightResolver( worldLights );
		var hash = new Dictionary<(int, int, int), List<int>>();
		var bricks = new HashSet<(int, int, int)>();
		(int, int, int) Key( Vector3 p, float size ) => ((int)MathF.Floor( p.x / size ), (int)MathF.Floor( p.y / size ), (int)MathF.Floor( p.z / size ));
		for ( var i = 0; i < refs.Length; i++ )
		{
			var key = Key( refs[i].Position, ProbeHashCell );
			if ( !hash.TryGetValue( key, out var list ) )
				hash[key] = list = [];
			list.Add( i );
			bricks.Add( Key( refs[i].Position, ProbeBrick ) );
		}

		int Nearest( Vector3 p )
		{
			var (cx, cy, cz) = Key( p, ProbeHashCell );
			var best = -1;
			var bestDistance = float.MaxValue;
			// Widen ring by ring; once something is found, one more ring covers anything nearer across a cell edge.
			for ( var ring = 0; ring <= 4; ring++ )
			{
				for ( var x = -ring; x <= ring; x++ )
					for ( var y = -ring; y <= ring; y++ )
						for ( var z = -ring; z <= ring; z++ )
						{
							if ( Math.Max( Math.Abs( x ), Math.Max( Math.Abs( y ), Math.Abs( z ) ) ) != ring || !hash.TryGetValue( (cx + x, cy + y, cz + z), out var list ) )
								continue;
							foreach ( var i in list )
							{
								var distance = refs[i].Position.DistanceSquared( p );
								if ( distance < bestDistance )
									(best, bestDistance) = (i, distance);
							}
						}
				if ( best >= 0 && MathF.Sqrt( bestDistance ) <= ring * ProbeHashCell )
					break;
			}
			return best;
		}

		var textures = new BspProbeTextures( $"source1/{Host.Ident}/{path}" );
		_probeTextures = textures;
		var root = new GameObject( false, "light probe volumes" ) { Parent = world };
		var counts = new Vector3Int( ProbeCells, ProbeCells, ProbeCells );
		Span<Vector3> cube = stackalloc Vector3[6];
		// The sun is indexed light 0 (see BuildEntities). The game's model shaders light a model with the sun whenever its
		// probe's sun visibility (skyDirSunVis.w) is above zero, shadowed by the cascades, and only use that visibility past
		// the last cascade. Probes store it as 8192 (lit) or 1 (shadowed, gate still open), so in cascade range every probe
		// gets the whole sun and the cascades decide.
		ReadOnlySpan<int> sunLight = [0, -1, -1, -1];
		Span<float> sunStrength = stackalloc float[4];
		foreach ( var (bx, by, bz) in bricks )
		{
			var mins = new Vector3( bx, by, bz ) * ProbeBrick;
			var data = new BspProbeTextureData( counts );
			for ( var z = 0; z < ProbeCells; z++ )
				for ( var y = 0; y < ProbeCells; y++ )
					for ( var x = 0; x < ProbeCells; x++ )
					{
						var position = mins + new Vector3( x + 0.5f, y + 0.5f, z + 0.5f ) * (ProbeBrick / (float)ProbeCells);
						cube.Clear();
						sunStrength[0] = 1;
						if ( Nearest( position ) is var nearest and >= 0 )
						{
							var probe = probes.AsSpan( refs[nearest].Probe * ProbeSize, ProbeSize );
							ProbeCube( probe, position, skyColor, worldLights, resolve, cube );
							sunStrength[0] = BinaryPrimitives.ReadInt16LittleEndian( probe[30..] ) > 0 ? 1 : 0;
						}
						data.Write( x + ProbeCells * (y + ProbeCells * z), cube, sunLight, sunStrength );
					}
			var go = new GameObject( false, $"light probes {bx} {by} {bz}" ) { Parent = root, LocalPosition = mins + ProbeBrick / 2f };
			var volume = go.AddComponent<LightProbeVolume>();
			volume.Bounds = new BBox( new Vector3( -ProbeBrick / 2f ), new Vector3( ProbeBrick / 2f ) );
			textures.Add( volume, counts, data );
			go.Enabled = true;
		}
		textures.Finish();
		root.Enabled = true;
	}

	/// <summary>One probe seen from <paramref name="position"/> as an ambient cube, scaled like the lightmaps.</summary>
	private static void ProbeCube( ReadOnlySpan<byte> probe, Vector3 position, Vector3 skyColor, RespawnBsp.WorldLight[] worldLights, Func<int, int> resolve, Span<Vector3> cube )
	{
		Span<float> v = stackalloc float[16];
		for ( var i = 0; i < v.Length; i++ )
			v[i] = BinaryPrimitives.ReadInt16LittleEndian( probe[(i * 2)..] ) / 8192f;
		var skyDirection = new Vector3( v[12], v[13], v[14] );
		Span<float> sh = stackalloc float[3];
		for ( var face = 0; face < 6; face++ )
		{
			var n = CubeAxes[face];
			for ( var colour = 0; colour < 3; colour++ )
				sh[colour] = MathF.Max( 0, n.x * v[colour * 4] + n.y * v[colour * 4 + 1] + n.z * v[colour * 4 + 2] + v[colour * 4 + 3] );
			cube[face] = (new Vector3( sh[0], sh[1], sh[2] ) + skyColor * SkyVisibility( n, skyDirection )) * LightScale;
		}
		for ( var slot = 0; slot < 4; slot++ )
		{
			var index = BinaryPrimitives.ReadInt16LittleEndian( probe[(36 + slot * 2)..] );
			var light = index >= 0 ? resolve( index ) : -1;
			if ( light < 0 || probe[32 + slot] == 0 )
				continue;
			var color = LightReaching( worldLights[light], position, out var direction ) * (probe[32 + slot] / 255f * LightScale);
			for ( var face = 0; face < 6; face++ )
				cube[face] += color * MathF.Max( 0, Vector3.Dot( CubeAxes[face], direction ) );
		}
	}

	/// <summary>The game's sky term (see r2_model.shader's SkyVisibility).</summary>
	private static float SkyVisibility( Vector3 normal, Vector3 direction )
	{
		var strength2 = direction.LengthSquared;
		var facing = Vector3.Dot( normal, direction );
		return Math.Clamp( (MathF.Max( strength2, facing ) + facing) * MathF.Sqrt( strength2 ) * 0.5f, 0, 1 );
	}

	/// <summary>
	/// A point or spot light's colour arriving at a point, before the surface's facing: the falloff and cone r2_model.shader's
	/// WorldLight gives it (see CreateWorldLightTexture), and the direction towards the light.
	/// </summary>
	private static Vector3 LightReaching( RespawnBsp.WorldLight light, Vector3 position, out Vector3 direction )
	{
		var toLight = light.Origin - position;
		var distance2 = toLight.LengthSquared;
		direction = toLight / MathF.Sqrt( MathF.Max( distance2, 1e-6f ) );
		var radius = light.Radius > 0 ? light.Radius : 0;
		var rcp = radius > 0 ? 1 / radius : 0;
		float falloff;
		if ( (light.Flags & 0x20) != 0 )
		{
			var window = MathF.Max( 1 - rcp * rcp * distance2 * (rcp * rcp * distance2), 0 );
			falloff = window * window / (distance2 + 1);
		}
		else
		{
			var x2 = Math.Clamp( MathF.Max( distance2 * rcp * rcp, rcp * rcp ), 0, 1 );
			falloff = 1 + light.Linear * radius * MathF.Sqrt( x2 ) + light.Quadratic * radius * radius * x2;
		}
		if ( light.Type == RespawnBsp.SpotLight )
		{
			var k = 1 / MathF.Max( light.StopDot - light.StopDot2, 1e-4f );
			var cone = Math.Clamp( -light.StopDot2 * k + Vector3.Dot( -light.Normal * k, direction ), 0, 1 );
			falloff *= float.Lerp( cone, cone * cone, Math.Clamp( light.Exponent - 1, 0, 1 ) );
		}
		return light.Intensity * MathF.Max( falloff, 0 );
	}

	/// <summary>
	/// Realtime environment maps over the map's envmap_volume brushes, which say where they reach and which wins. The
	/// map's baked cubemaps came back missing (black) once the built scene was serialized and reloaded.
	/// </summary>
	private static void BuildEnvironmentMaps( List<Dictionary<string, string>> entities, GameObject world )
	{
		var volumes = entities.Where( e => e.GetValueOrDefault( "classname" ) == "envmap_volume" ).ToList();
		if ( volumes.Count == 0 )
			return;
		var root = new GameObject( false, "envmap volumes" ) { Parent = world };
		foreach ( var volume in volumes )
		{
			var bounds = new BBox(
				ParseVector( volume.GetValueOrDefault( "*trigger_bounds_mins" ) ),
				ParseVector( volume.GetValueOrDefault( "*trigger_bounds_maxs" ) ) );
			var origin = ParseVector( volume.GetValueOrDefault( "origin" ) );
			var go = new GameObject( false, volume.GetValueOrDefault( "target" ) is { Length: > 0 } target ? $"envmap {target}" : "envmap" )
			{
				Parent = root,
				WorldPosition = origin + bounds.Center,
			};
			var probe = go.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			probe.Bounds = new BBox( -bounds.Extents, bounds.Extents );
			probe.Priority = int.TryParse( volume.GetValueOrDefault( "priority" ), out var priority ) ? Math.Clamp( priority, 0, 100 ) : 0;
			probe.TintColor = new Color( LightScale, LightScale, LightScale );
			go.Enabled = true;
		}
		root.Enabled = true;
	}

	/// <summary>
	/// 2D skybox using Titanfall 2's sky cubemap (materials/skies/skycube.vtf) wrapped in s&amp;box's sky shader, with
	/// SkyIndirectLighting disabled so it does not flood lightmapped floors with unscaled sky specular.
	/// </summary>
	private void BuildSky2D( GameObject world )
	{
		var sky = new GameObject( false, "sky" ) { Parent = world, IsStatic = true };
		sky.Tags.Add( "source1_skybox2d" );
		var component = sky.AddComponent<SkyBox2D>();
		component.SkyIndirectLighting = false;
		if ( LoadSkyMaterial() is { } material )
			component.SkyMaterial = material;
		sky.Enabled = true;
	}

	private Material LoadSkyMaterial()
	{
		const string SkyTexturePath = "materials/skies/skycube.vtf";
		Texture texture = null;
		if ( Host.GetContentPath( SkyTexturePath ) is { } mountedPath )
		{
			try
			{
				var loaded = Texture.Load( $"{mountedPath}.vtex", false );
				if ( loaded is { IsValid: true, IsError: false } )
					texture = loaded;
			}
			catch ( Exception e ) when ( e is IOException or InvalidDataException or NotSupportedException )
			{
				Log.Trace( $"Sky cubemap VTF loader fallback for '{SkyTexturePath}': {e.Message}" );
			}
		}

		if ( texture is null && Host.TryOpenContentFile( SkyTexturePath, out var stream ) )
		{
			using ( stream )
			{
				var bytes = new byte[stream.Length];
				stream.ReadExactly( bytes );
				texture = ReadFirstCubemapVtf( bytes, $"source1/{Host.Ident}/skies/skycube.vtex" );
			}
		}

		if ( texture is not { IsValid: true, IsError: false } )
			return null;

		_skyTexture = texture;
		var material = Material.Create( $"source1/{Host.Ident}/skies/skycube.vmat", "shaders/sky.shader", false );
		if ( material is not { IsValid: true } )
			return null;
		material.Set( "g_tSkyTexture", texture );
		material.Set( "SkyTexture", texture );
		material.Set( "SkyTint", Color.White );
		return material;
	}

	/// <summary>Reads frame 0 of a Respawn BC6H cubemap VTF (7.5, format 66) as a named cube texture.</summary>
	private static Texture ReadFirstCubemapVtf( byte[] vtf, string name )
	{
		const uint VtfMagic = 0x00465456;
		const uint EnvmapFlag = 0x4000;
		const int Bc6hFormat = 66;
		const uint ImageResourceTag = 0x30;
		if ( vtf.Length < 80 || BinaryPrimitives.ReadUInt32LittleEndian( vtf ) != VtfMagic )
			return null;
		int width = BinaryPrimitives.ReadUInt16LittleEndian( vtf.AsSpan( 16 ) );
		int height = BinaryPrimitives.ReadUInt16LittleEndian( vtf.AsSpan( 18 ) );
		var flags = BinaryPrimitives.ReadUInt32LittleEndian( vtf.AsSpan( 20 ) );
		int frames = BinaryPrimitives.ReadUInt16LittleEndian( vtf.AsSpan( 24 ) );
		var format = BinaryPrimitives.ReadInt32LittleEndian( vtf.AsSpan( 52 ) );
		int mips = vtf[56];
		if ( format != Bc6hFormat || (flags & EnvmapFlag) == 0 || width != height || frames < 1 || mips < 1 )
			return null;

		var resources = BinaryPrimitives.ReadInt32LittleEndian( vtf.AsSpan( 68 ) );
		var offset = -1;
		for ( var r = 0; r < resources && 80 + r * 8 + 8 <= vtf.Length; r++ )
		{
			if ( (BinaryPrimitives.ReadUInt32LittleEndian( vtf.AsSpan( 80 + r * 8 ) ) & 0xFFFFFF) == ImageResourceTag )
				offset = BinaryPrimitives.ReadInt32LittleEndian( vtf.AsSpan( 84 + r * 8 ) );
		}
		int FaceBytes( int mip ) => Math.Max( 1, (Math.Max( 1, width >> mip ) + 3) / 4 ) * Math.Max( 1, (Math.Max( 1, height >> mip ) + 3) / 4 ) * 16;
		var total = Enumerable.Range( 0, mips ).Sum( mip => FaceBytes( mip ) * 6 * frames );
		if ( offset < 0 || offset + total > vtf.Length )
			return null;

		var data = new byte[total / frames];
		int source = offset, written = 0;
		for ( var mip = mips - 1; mip >= 0; mip-- )
		{
			var cube = FaceBytes( mip ) * 6;
			vtf.AsSpan( source, cube ).CopyTo( data.AsSpan( written ) );
			written += cube;
			source += cube * frames;
		}
		return Texture.CreateCube( width, height, ImageFormat.BC6H ).WithName( name ).WithData( data ).WithMips( mips ).Finish();
	}
}

partial class RespawnMapLoader
{
	/// <summary>
	/// Attaches retail Respawn piecewise height and directional sun-cone fog (<see cref="RespawnHeightFog"/>)
	/// with priority-ordered fog_volume switching for r2_model.shader, plus a native s&amp;box Fog approximation
	/// for non-R2 shaders. r2_model.shader skips native Fog whenever R2 height fog is active.
	/// </summary>
	private static void BuildHeightFog( List<Dictionary<string, string>> entities, RespawnBsp.ModelEntry[] bspModels, GameObject world )
	{
		PopulateFogVolumeBounds( entities, bspModels );
		var masterController = RespawnHeightFog.SelectDefaultController( entities, Vector3.Zero );
		if ( masterController is null )
			return;

		var fogObject = new GameObject( true, "r2 height fog" ) { Parent = world };
		fogObject.AddComponent<RespawnHeightFog>().Configure( entities, LightScale );
		CreateNativeFog( masterController, world );
	}

	private static void PopulateFogVolumeBounds( List<Dictionary<string, string>> entities, RespawnBsp.ModelEntry[] bspModels )
	{
		// Fill AABB bounds from BSP inline brush models for fog_volumes that omit *trigger_bounds_*.
		foreach ( var entity in entities )
		{
			if ( !string.Equals( entity.GetValueOrDefault( "classname" ), "fog_volume", StringComparison.OrdinalIgnoreCase )
				|| entity.ContainsKey( "*trigger_bounds_mins" ) )
				continue;
			if ( TryReadVolumeBounds( entity, bspModels ) is not { } box )
				continue;
			entity.TryAdd( "origin", "0 0 0" );
			entity["*trigger_bounds_mins"] = $"{box.Mins.x.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )} {box.Mins.y.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )} {box.Mins.z.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )}";
			entity["*trigger_bounds_maxs"] = $"{box.Maxs.x.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )} {box.Maxs.y.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )} {box.Maxs.z.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )}";
		}
	}

	private static void CreateNativeFog( Dictionary<string, string> entity, GameObject world )
	{
		var enabled = Number( entity, "fogenable", 1 ) != 0;
		var opacity = Math.Clamp( Number( entity, "fogdensity", Number( entity, "fogmaxdensity", 1 ) ), 0f, 1f );
		var halfTop = Number( entity, "foghalfdisttop", Number( entity, "fogend" ) );
		if ( !enabled || opacity <= 0.001f || halfTop <= 0f )
			return;
		var go = new GameObject( false, entity.GetValueOrDefault( "targetname" ) ?? "fog" ) { Parent = world };
		var fog = go.AddComponent<Fog>();
		fog.FogEnabled = true;
		fog.Mode = FogMode.Exponential;
		fog.DistanceMetric = FogDistanceMetric.Radial;
		fog.StartDistance = MathF.Max( 0, Number( entity, "fogdistoffset", Number( entity, "fogstart" ) ) );
		fog.AttenuationDistance = halfTop / MathF.Log( 2 ) / opacity;
		fog.MaximumOpacity = opacity;
		fog.ColorSource = FogColorSource.Constant;
		fog.SunLightingEnabled = false;
		fog.SkyAffect = Number( entity, "forceontosky" ) != 0 ? 1 : 0;
		// Native Fog.HeightEnabled applies by altitude with zero distance falloff (fog.slangh),
		// which paints solid grey fog onto close non-R2 models (player/props) below fogztop.
		fog.HeightEnabled = false;
		var color = FogColor( entity, "fogcolor", Number( entity, "fogcolorstrength", 1 ) );
		var directional = Number( entity, "fogdircolorstrength" );
		fog.Color = color;
		if ( directional > 0 )
		{
			fog.DirectionalColorEnabled = true;
			fog.Color = (color + FogColor( entity, "fogdircolor", directional ) * 0.5f).WithAlpha( 1 );
			fog.SecondaryColor = color;
			var angles = ParseVector( entity.GetValueOrDefault( Number( entity, "use_angles" ) != 0 ? "angles" : "fogangles" ) );
			fog.ColorDirection = new Angles( angles.x, angles.y, 0 ).Forward;
		}
		go.Enabled = true;
	}

	private static RespawnFogParameters ResolveSkyboxFog( List<Dictionary<string, string>> entities, RespawnBsp.ModelEntry[] bspModels, SkyRoom sky )
	{
		const float SkyboxMaxOpacity = 0.65f;
		var skyCamera = sky.Camera;
		var useWorldFog = skyCamera is null || IsFlagTrue( skyCamera.GetValueOrDefault( "useworldfog" ) );
		if ( useWorldFog )
			PopulateFogVolumeBounds( entities, bspModels );
		var worldController = useWorldFog ? RespawnHeightFog.SelectDefaultController( entities, Vector3.Zero ) : null;
		var fogEntity = worldController ?? skyCamera;
		if ( fogEntity is null )
			return default;
		var parameters = RespawnFogParameters.FromEntity( fogEntity, LightScale ).WithMaxOpacity( SkyboxMaxOpacity );
		if ( parameters.Density.w <= 0.001f )
			return default;
		return parameters.AtOriginZ( sky.Origin.z );
	}

	private static float Number( Dictionary<string, string> entity, string key, float fallback = 0 ) =>
		float.TryParse( entity.GetValueOrDefault( key ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) && float.IsFinite( value ) ? value : fallback;

	private static bool IsFlagTrue( string value ) => value is not null
		&& (value == "1" || value.Equals( "true", StringComparison.OrdinalIgnoreCase ) || value.Equals( "yes", StringComparison.OrdinalIgnoreCase ));

	private static Color FogColor( Dictionary<string, string> entity, string key, float strength )
	{
		var c = ParseVector( entity.GetValueOrDefault( key ) ).Clamp( 0, 255 );
		return (new Color32( (byte)c.x, (byte)c.y, (byte)c.z ).ToColor( true ) * strength * LightScale).WithAlpha( 1 );
	}

	private static BBox? TryReadVolumeBounds( Dictionary<string, string> entity, RespawnBsp.ModelEntry[] bspModels )
	{
		if ( entity.TryGetValue( "*trigger_bounds_mins", out var minsText ) && entity.TryGetValue( "*trigger_bounds_maxs", out var maxsText ) )
			return new BBox( ParseVector( minsText ), ParseVector( maxsText ) );
		var model = entity.GetValueOrDefault( "model" ) ?? "";
		if ( model.StartsWith( '*' ) && int.TryParse( model.AsSpan( 1 ), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index )
			&& index > 0 && index < bspModels.Length )
			return new BBox( bspModels[index].Mins, bspModels[index].Maxs );
		return null;
	}
}
