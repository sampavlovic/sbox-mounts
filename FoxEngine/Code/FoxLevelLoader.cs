using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using FoxEngine.Formats;
using Num = System.Numerics;

namespace FoxEngine;

/// <summary>
/// A Phantom Pain location as a mounted scene: StaticModel/StaticModelArray placements and lights from the
/// location's level .fox2 files, its reflection cube maps, its terrain (<see cref="FoxTerrainLoader"/>) when it has one,
/// and the collision the level places on its own (<see cref="FoxLevelCollisionLoader"/>).
/// </summary>
internal sealed class FoxLevelLoader( FoxGameMount mount, string location, FoxTerrainLoader terrain, FoxLevelCollisionLoader collision ) : SceneLoader<FoxGameMount>
{
	// Calibration knob: Fox lumen to s&box light brightness
	const float LumenToBrightness = 1 / 5000f;

	static readonly ulong StaticModel = FoxHashing.StrCode64( "StaticModel" );
	static readonly ulong StaticModelArray = FoxHashing.StrCode64( "StaticModelArray" );
	static readonly ulong[] PointLights = [FoxHashing.StrCode64( "PointLight" ), FoxHashing.StrCode64( "TppPointLight" )];
	static readonly ulong[] SpotLights = [FoxHashing.StrCode64( "SpotLight" ), FoxHashing.StrCode64( "TppSpotLight" )];
	static readonly ulong Transforms = FoxHashing.StrCode64( "transforms" );
	static readonly ulong ReflectionSetting = FoxHashing.StrCode64( "GrReflectionSetting" );
	static readonly ulong ReflectionTrap = FoxHashing.StrCode64( "TppReflectionSettingTrapCallbackDataElement" );
	static readonly ulong BoxShape = FoxHashing.StrCode64( "BoxShape" );

	// Mother Base ships every layout, upgrade stage and FOB variant of the base at once, each platform modelled at the
	// origin and placed by the game's scripts. Only the command platform loads: its own block, plus the railings that
	// close the sockets where bridges to other platforms would attach. And the sky block, for its reflection cube map
	static readonly Regex MotherBase = new( @"/block_unique/mtbs_uni0000\.fox2$|/block_cp/mtbs_plnt0_cp\d+_off\.fox2$|/block_common/mtbs_common_sky\.fox2$" );

	protected override void BuildScene()
	{
		mount.KeepPackagesOpen( true );
		try { BuildLevel(); }
		finally { mount.KeepPackagesOpen( false ); }
	}

	void BuildLevel()
	{
		var sun = new GameObject( true, "sun" ) { WorldRotation = Rotation.From( 50, 135, 0 ) };
		sun.AddComponent<DirectionalLight>();
		sun.AddComponent<AmbientLight>();
		new GameObject( true, "sky" ).AddComponent<SkyBox2D>();

		// The game's fog is time-of-day weather data (.twpf), not read. Default sky-coloured haze instead
		new GameObject( true, "fog" ).AddComponent<Fog>().AttenuationDistance = 100000;

		var models = new GameObject( true, "models" );
		var lights = new GameObject( true, "lights" );
		var placements = new Dictionary<string, List<Transform>>();
		var folders = new Dictionary<string, List<(string Model, Transform Transform)>>();
		var reflections = new List<(string Folder, Fox2File File, Fox2Entity Entity)>();

		foreach ( var (path, fox2) in ReadLevel( mount, location ) )
		{
			var folder = path[..path.LastIndexOf( '/' )];
			foreach ( var entity in fox2.Entities )
			{
				if ( entity.Class == StaticModel )
				{
					if ( WorldMatrix( fox2, entity, 0 ) is { } matrix )
						AddModel( fox2, entity, placements, folders, folder, matrix );
				}
				else if ( entity.Class == StaticModelArray && entity.Properties.TryGetValue( Transforms, out var transforms ) )
				{
					// Row-major, row vectors, translation in the last row: same convention as System.Numerics, already world space
					foreach ( float[] m in transforms.Values )
						AddModel( fox2, entity, placements, folders, folder, new Num.Matrix4x4( m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15] ) );
				}
				else if ( PointLights.Contains( entity.Class ) || SpotLights.Contains( entity.Class ) )
				{
					if ( WorldMatrix( fox2, entity, 0 ) is { } matrix )
						AddLight( fox2, entity, lights, matrix, SpotLights.Contains( entity.Class ) );
				}
				else if ( entity.Class == ReflectionSetting || entity.Class == ReflectionTrap )
				{
					reflections.Add( (folder, fox2, entity) );
				}
			}
		}

		// One GameObject per model, not per placement: Afghanistan stands 70,000 props, and a scene that size takes
		// the editor a minute to open however fast it's built
		var modelBounds = new Dictionary<string, BBox?>();
		foreach ( var (path, transforms) in placements )
		{
			var instances = new GameObject( models, true, System.IO.Path.GetFileName( path ).Split( '.' )[0] ).AddComponent<FoxModelInstances>();
			instances.Model = Model.Load( path );
			instances.Instances = transforms;
			modelBounds[path] = instances.Model is { MeshCount: > 0 } model ? model.Bounds : null;
		}

		// What each block folder's props cover, for its reflection cube map
		var bounds = new Dictionary<string, BBox>();
		foreach ( var (folder, placed) in folders )
		{
			foreach ( var (path, transform) in placed )
			{
				var box = modelBounds[path] is { } local ? local.Transform( transform ) : BBox.FromPositionAndSize( transform.Position );
				bounds[folder] = bounds.TryGetValue( folder, out var b ) ? b.AddBBox( box ) : box;
			}
		}

		AddReflections( reflections, bounds );

		if ( terrain is not null && GameResource.Load<TerrainStorage>( terrain.Path ) is { } storage )
		{
			var go = new GameObject( true, "terrain" ) { WorldPosition = terrain.Origin };
			var component = go.Components.Create<Terrain>( false );
			component.Storage = storage;
			component.Enabled = true;
		}

		if ( Model.Load( collision.Path ) is { Physics.Parts.Count: > 0 } walls )
		{
			var go = new GameObject( true, "collision" ) { IsStatic = true };
			go.AddComponent<ModelCollider>().Model = walls;
		}
	}

	/// <summary>
	/// Fox reflections are one cube map at a time, never captured at runtime. GrReflectionSetting sets the location's,
	/// and a trap (GeoTrap) whose condition runs a TppReflectionSettingTrapCallbackDataElement swaps in another while the
	/// player is inside its box shapes. Here the location's covers the bounds of its block's props (block_common: all of
	/// them), the traps' cover their boxes at a higher priority. Every probe uses the game's own cube map.
	/// </summary>
	void AddReflections( List<(string Folder, Fox2File File, Fox2Entity Entity)> reflections, Dictionary<string, BBox> bounds )
	{
		if ( reflections.Count == 0 )
			return;

		var root = new GameObject( true, "reflections" );
		BBox? everything = bounds.Count == 0 ? null : bounds.Values.Aggregate( ( a, b ) => a.AddBBox( b ) );

		foreach ( var (folder, fox2, entity) in reflections )
		{
			if ( !fox2.Strings.TryGetValue( entity.Get<ulong>( "reflectionTexturePath" ), out var cube ) || mount.GetTexturePath( cube ) is not { } texture )
				continue;

			if ( entity.Class == ReflectionSetting )
			{
				// The location-wide cube is at infinity in the game. s&box box-projects every probe, so it gets a box
				// far past the level, which leaves directions next to unchanged inside it
				var area = folder.EndsWith( "/block_common" ) ? everything?.Grow( everything.Value.Size.Length * 4 ) : bounds.TryGetValue( folder, out var b ) ? b : null;
				if ( area is { } box )
					AddProbe( root, fox2, entity, texture, box, 0 );

				continue;
			}

			// Callback -> its GeoModuleCondition -> the GeoTrap it's under -> the trap's box shapes
			if ( !fox2.ByAddress.TryGetValue( (uint)entity.Get<ulong>( "owner" ), out var condition ) || !fox2.ByAddress.TryGetValue( (uint)condition.Get<ulong>( "parent" ), out var trap )
				|| !trap.Properties.TryGetValue( FoxHashing.StrCode64( "children" ), out var children ) )
				continue;

			foreach ( ulong child in children.Values )
			{
				if ( !fox2.ByAddress.TryGetValue( (uint)child, out var shape ) || shape.Class != BoxShape || WorldMatrix( fox2, shape, 0 ) is not { } matrix )
					continue;

				// A box shape is the unit cube [-0.5, 0.5] under its transform
				var corners = new List<Vector3>();
				for ( int i = 0; i < 8; i++ )
					corners.Add( FoxSpace.Position( Num.Vector3.Transform( new Num.Vector3( (i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2) - 0.5f ), matrix ) ) );

				AddProbe( root, fox2, trap, texture, BBox.FromPoints( corners ), 50 );
			}
		}
	}

	/// <summary>
	/// A cube map probe over <paramref name="area"/> (s&amp;box world space). Its local axes are Fox's world axes, so it
	/// samples the cube with the same directions the game does.
	/// </summary>
	static void AddProbe( GameObject root, Fox2File fox2, Fox2Entity entity, string texture, BBox area, int priority )
	{
		var name = fox2.Strings.GetValueOrDefault( entity.Get<ulong>( "name" ), "reflection" );
		var go = new GameObject( root, true, name ) { WorldPosition = area.Center, WorldRotation = FoxSpace.Axes };
		var probe = go.AddComponent<EnvmapProbe>();
		probe.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
		probe.Texture = Texture.Load( texture );
		probe.Projection = SceneCubemap.ProjectionMode.Box;
		probe.Bounds = BBox.FromPoints( area.Corners.Select( c => FoxSpace.Axes.Inverse * (c - area.Center) ) );
		probe.Priority = priority;
	}

	/// <summary>
	/// Every level .fox2 of a location, parsed in parallel. block_large holds buildings/props, block_small cliffs/foliage/terrain,
	/// block_common shared bits.
	/// </summary>
	internal static IEnumerable<(string Path, Fox2File File)> ReadLevel( FoxGameMount mount, string location )
	{
		var files = new ConcurrentBag<(string, Fox2File)>();
		var prefix = $"assets/tpp/level/location/{location}/block_";
		mount.ForEachLevelFile( p => p.StartsWith( prefix ) && p.EndsWith( ".fox2" ) && (location != "mtbs" || MotherBase.IsMatch( p )), ( path, data ) => files.Add( (path, Fox2File.Read( data )) ) );
		return files;
	}

	void AddModel( Fox2File fox2, Fox2Entity entity, Dictionary<string, List<Transform>> placements, Dictionary<string, List<(string, Transform)>> folders, string folder, Num.Matrix4x4 matrix )
	{
		// The model, or for a placement without one, its collision on its own
		var modelPath = fox2.Strings.TryGetValue( entity.Get<ulong>( "modelFile" ), out var fmdl ) ? mount.GetModelPath( fmdl ) : null;
		if ( modelPath is null && fox2.Strings.TryGetValue( entity.Get<ulong>( "geomFile" ), out var geom ) )
			modelPath = mount.GetModelPath( geom );

		if ( modelPath is null )
			return;

		if ( !placements.TryGetValue( modelPath, out var transforms ) )
			placements[modelPath] = transforms = new();

		if ( !folders.TryGetValue( folder, out var placed ) )
			folders[folder] = placed = new();

		var transform = FromFox( matrix );
		transforms.Add( transform );
		placed.Add( (modelPath, transform) );
	}

	static void AddLight( Fox2File fox2, Fox2Entity entity, GameObject parent, Num.Matrix4x4 matrix, bool spot )
	{
		var colour = entity.Get<Num.Vector4>( "color" );
		var tint = Kelvin( entity.Get<float>( "temperature" ) );
		var brightness = Math.Clamp( entity.Get<float>( "lumen" ) * LumenToBrightness, 0.1f, 20f );
		var lightColor = new Color( colour.X * tint.r, colour.Y * tint.g, colour.Z * tint.b ) * brightness;
		var radius = entity.Get<float>( "outerRange" ) * FoxSpace.MetersToInches;

		var name = fox2.Strings.GetValueOrDefault( entity.Get<ulong>( "name" ), "light" );
		var go = new GameObject( parent, true, name ) { WorldTransform = FromFox( matrix ).WithScale( 1 ) };

		if ( !spot )
		{
			var point = go.AddComponent<PointLight>();
			point.LightColor = lightColor;
			point.Radius = radius;
			return;
		}

		// Spots shine towards reachPoint (local space), s&box spots shine down +X
		var reach = entity.Get<Num.Vector4>( "reachPoint" );
		var direction = Num.Vector3.TransformNormal( new( reach.X, reach.Y, reach.Z ), matrix );
		if ( direction.LengthSquared() > 0 )
			go.WorldRotation = Rotation.LookAt( FoxSpace.Direction( direction ) );

		var light = go.AddComponent<SpotLight>();
		light.LightColor = lightColor;
		light.Radius = radius;
		light.ConeOuter = entity.Get<float>( "umbraAngle" ) / 2;
		light.ConeInner = Math.Min( entity.Get<float>( "penumbraAngle" ), entity.Get<float>( "umbraAngle" ) ) / 2;
	}

	/// <summary>Locator world matrix in Fox space: its TransformEntity composed with its parents'.</summary>
	static Num.Matrix4x4? WorldMatrix( Fox2File fox2, Fox2Entity entity, int depth )
	{
		if ( depth > 16 || !fox2.ByAddress.TryGetValue( (uint)entity.Get<ulong>( "transform" ), out var t ) )
			return null;

		var s = t.Get<Num.Vector4>( "transform_scale" );
		var q = t.Get<Num.Vector4>( "transform_rotation_quat" );
		var p = t.Get<Num.Vector4>( "transform_translation" );
		var local = Num.Matrix4x4.CreateScale( s.X, s.Y, s.Z ) * Num.Matrix4x4.CreateFromQuaternion( new( q.X, q.Y, q.Z, q.W ) ) * Num.Matrix4x4.CreateTranslation( p.X, p.Y, p.Z );

		return fox2.ByAddress.TryGetValue( (uint)entity.Get<ulong>( "parent" ), out var parent ) && WorldMatrix( fox2, parent, depth + 1 ) is { } parentMatrix
			? local * parentMatrix
			: local;
	}

	static Transform FromFox( Num.Matrix4x4 matrix )
	{
		Num.Matrix4x4.Decompose( matrix, out var scale, out var rotation, out var position );
		return new Transform( FoxSpace.Position( position ), FoxSpace.Rotation( rotation ), FoxSpace.Direction( scale ) );
	}

	/// <summary>Approximate blackbody colour (Tanner Helland's fit), 0-1.</summary>
	static (float r, float g, float b) Kelvin( float kelvin )
	{
		if ( kelvin <= 0 ) return (1, 1, 1);
		float t = Math.Clamp( kelvin, 1000, 40000 ) / 100;
		float r = t <= 66 ? 255 : 329.698727446f * MathF.Pow( t - 60, -0.1332047592f );
		float g = t <= 66 ? 99.4708025861f * MathF.Log( t ) - 161.1195681661f : 288.1221695283f * MathF.Pow( t - 60, -0.0755148492f );
		float b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231f * MathF.Log( t - 10 ) - 305.0447927307f;
		return (Math.Clamp( r, 0, 255 ) / 255, Math.Clamp( g, 0, 255 ) / 255, Math.Clamp( b, 0, 255 ) / 255);
	}
}

/// <summary>
/// The collision a location places on its own rather than on a model: the .geoms each GeoxGeomSetLoader loads, already
/// in world space. Invisible walls along paths, blockers around gimmicks and props. Only character collision is kept.
/// </summary>
internal sealed class FoxLevelCollisionLoader( FoxGameMount mount, string location ) : ResourceLoader<FoxGameMount>
{
	static readonly ulong GeomSetLoader = FoxHashing.StrCode64( "GeoxGeomSetLoader" );

	protected override object Load()
	{
		var sets = new HashSet<string>();
		foreach ( var (_, fox2) in FoxLevelLoader.ReadLevel( mount, location ) )
		{
			foreach ( var entity in fox2.Entities.Where( e => e.Class == GeomSetLoader ) )
			{
				if ( fox2.Strings.TryGetValue( entity.Get<ulong>( "geomSetFile" ), out var path ) )
					sets.Add( FoxGameMount.NormalizePath( path ) );
			}
		}

		var shapes = new ConcurrentBag<(List<Vector3> Points, List<int> Indices)>();
		mount.ForEachLevelFile( sets.Contains, ( _, data ) =>
		{
			var (points, indices) = GeomFile.ReadCharacterCollision( data );
			if ( indices.Count > 0 )
				shapes.Add( (points.Select( FoxSpace.Position ).ToList(), indices) );
		} );

		var builder = Model.Builder.WithName( Path );
		foreach ( var (points, indices) in shapes )
			builder.AddCollisionMesh( points, indices );

		return builder.Create();
	}
}
