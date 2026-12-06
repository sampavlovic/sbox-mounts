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
		var root = new GameObject( false, "light probe volumes" ) { Parent = world };
		var counts = new Vector3Int( ProbeCells, ProbeCells, ProbeCells );
		var brickList = bricks.ToArray();
		var brickData = new BspProbeTextureData[brickList.Length];
		Sandbox.Utility.Parallel.For( 0, brickList.Length, b =>
		{
			Span<Vector3> cube = stackalloc Vector3[6];
			// The sun is indexed light 0 (see BuildEntities). The game's model shaders light a model with the sun whenever its
			// probe's sun visibility (skyDirSunVis.w) is above zero, shadowed by the cascades, and only use that visibility past
			// the last cascade. Probes store it as 8192 (lit) or 1 (shadowed, gate still open), so in cascade range every probe
			// gets the whole sun and the cascades decide.
			ReadOnlySpan<int> sunLight = [0, -1, -1, -1];
			Span<float> sunStrength = stackalloc float[4];
			var (bx, by, bz) = brickList[b];
			var mins = new Vector3( bx, by, bz ) * ProbeBrick;
			var data = brickData[b] = new BspProbeTextureData( counts );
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
		} );
		foreach ( var (b, (bx, by, bz)) in brickList.Index() )
		{
			var go = new GameObject( false, $"light probes {bx} {by} {bz}" ) { Parent = root, LocalPosition = new Vector3( bx, by, bz ) * ProbeBrick + ProbeBrick / 2f };
			var volume = go.AddComponent<LightProbeVolume>();
			volume.Bounds = new BBox( new Vector3( -ProbeBrick / 2f ), new Vector3( ProbeBrick / 2f ) );
			textures.Add( volume, counts, brickData[b] );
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
			var go = new GameObject( false, volume.GetValueOrDefault( "target" ) is { Length: > 0 } target ? $"envmap {target}" : "envmap" )
			{
				Parent = root,
				WorldPosition = ParseVector( volume.GetValueOrDefault( "origin" ) ),
			};
			var probe = go.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			probe.Bounds = new BBox( ParseVector( volume.GetValueOrDefault( "*trigger_bounds_mins" ) ), ParseVector( volume.GetValueOrDefault( "*trigger_bounds_maxs" ) ) );
			probe.Priority = int.TryParse( volume.GetValueOrDefault( "priority" ), out var priority ) ? Math.Clamp( priority, 0, 100 ) : 0;
			go.Enabled = true;
		}
		root.Enabled = true;
	}
}

partial class RespawnMapLoader
{
	/// <summary>The map's fog from its env_fog_controller; the 3D skybox draws the same fog, scaled with it.</summary>
	private static void BuildFog( List<Dictionary<string, string>> entities, GameObject world )
	{
		var controller = entities.Where( e => e.GetValueOrDefault( "classname" ) == "env_fog_controller" )
			.MaxBy( e => Number( e, "foghalfdisttop" ) );
		if ( controller is not null && Number( controller, "fogenable", 1 ) != 0 )
			CreateFog( controller, world );
	}

	private static float Number( Dictionary<string, string> entity, string key, float fallback = 0 ) =>
		float.TryParse( entity.GetValueOrDefault( key ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) ? value : fallback;

	/// <summary>
	/// Approximates Respawn's fog with s&amp;box's gradient fog. Respawn's, as its uber shaders compute it, is exponential
	/// (from half distances, denser below fogzbottom than above fogztop), its opacity multiplied by fogdensity, coloured
	/// fogcolor and warming towards fogdircolor in a cone. Here: the density above fogztop, where maps are played, as
	/// 1 - 2^(-d / half) approximated by sqrt over three e-folding lengths past fogdistoffset, capped at fogdensity; the
	/// gradient's height term held at full everywhere; and a quarter of the directional colour mixed in, as the cone covers
	/// part of the view. Colours are scaled like the map's lighting.
	/// </summary>
	private static void CreateFog( Dictionary<string, string> entity, GameObject world )
	{
		var go = new GameObject( false, entity.GetValueOrDefault( "targetname" ) ?? "fog" ) { Parent = world, WorldPosition = new Vector3( 0, 0, 1e6f ) };
		var halfTop = Number( entity, "foghalfdisttop" );
		var color = FogColor( entity, "fogcolor", Number( entity, "fogcolorstrength", 1 ) )
			+ FogColor( entity, "fogdircolor", Number( entity, "fogdircolorstrength" ) ) * 0.25f;
#pragma warning disable CS0618 // The gradient fog is legacy, but caps opacity like Respawn's fogdensity.
		var fog = go.AddComponent<GradientFog>();
#pragma warning restore CS0618
		fog.Color = color.WithAlpha( Math.Clamp( Number( entity, "fogdensity", 1 ), 0, 1 ) );
		fog.StartDistance = MathF.Max( 0, Number( entity, "fogdistoffset" ) );
		fog.EndDistance = fog.StartDistance + (halfTop > 0 ? 3 * halfTop / MathF.Log( 2 ) : 1e7f);
		fog.FalloffExponent = 0.5f;
		fog.Height = 1;
		go.Enabled = true;
	}

	private static Color FogColor( Dictionary<string, string> entity, string key, float strength )
	{
		var c = ParseVector( entity.GetValueOrDefault( key ) ).Clamp( 0, 255 );
		return (new Color32( (byte)c.x, (byte)c.y, (byte)c.z ).ToColor( true ) * strength * LightScale).WithAlpha( 1 );
	}
}
