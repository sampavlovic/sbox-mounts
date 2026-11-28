using Sandbox.Mounting;
using System;
using System.IO;

namespace HedgehogEngine;

/// <summary>
/// One terrain group (tg-XXXX) as a single model in stage space, lit by its baked GI. Its .terrain-model and
/// .terrain-instanceinfo files ship in a cabinet inside Stage.pfd; each instance info is
/// { model name*, row-major 4x4 matrix*, instance name* }.
/// </summary>
public class TerrainGroupLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	protected override object Load()
	{
		var group = System.IO.Path.GetFileNameWithoutExtension( file );
		var ar = Host.ReadPacked( archive, group + ".ar" ) ?? throw new FileNotFoundException( $"{group}.ar is in neither Stage.pfi nor Stage-Add.pfi of {archive.Path}" );
		var files = Archive.Entries( ar ).ToDictionary( e => e.Name, e => ar.AsSpan( e.Offset, e.Size ).ToArray(), StringComparer.OrdinalIgnoreCase );

		var meshes = new ModelLoader.MeshSet( Host, archive, Path, false );
		foreach ( var (name, data) in files )
		{
			if ( !name.EndsWith( ".terrain-instanceinfo", StringComparison.OrdinalIgnoreCase ) ) continue;

			var info = new Mirage( data );
			var model = info.Str( info.Ptr( info.Root ) ) + ".terrain-model";
			if ( !files.TryGetValue( model, out var modelData ) )
				throw new FileNotFoundException( $"{group}: {name} places missing {model}" );

			int at = info.Ptr( info.Root + 4 );
			var m = new System.Numerics.Matrix4x4(
				info.F32( at ), info.F32( at + 16 ), info.F32( at + 32 ), info.F32( at + 48 ),
				info.F32( at + 4 ), info.F32( at + 20 ), info.F32( at + 36 ), info.F32( at + 52 ),
				info.F32( at + 8 ), info.F32( at + 24 ), info.F32( at + 40 ), info.F32( at + 56 ),
				info.F32( at + 12 ), info.F32( at + 28 ), info.F32( at + 44 ), info.F32( at + 60 ) );
			meshes.Add( new Mirage( modelData ), m, Host.LoadGI( archive, info.Str( info.Ptr( info.Root + 8 ) ) ) );
		}
		return meshes.Create();
	}
}

/// <summary>
/// A whole stage, lit the way Source 1 maps are: every light is baked, so terrain only gets light from its GI
/// and the sun term in hedgehog.shader, and stays out of shadow maps. The sun's realtime shadows hold dynamic
/// casters only (mixed shadows), and everything else reaches the baked sun through the light field's probes.
/// </summary>
public class StageLoader( Archive archive ) : SceneLoader<GenerationsMount>
{
	/// <summary>The sun's bake index; hedgehog.shader reads it for terrain.</summary>
	public const int SunIndex = 0;

	protected override void BuildScene()
	{
		// Characters walk the stage: the scene generates a navmesh when it loads (a few seconds on the loading screen).
		Game.ActiveScene.NavMesh.IsEnabled = true;

		int sun = -1;
		Vector3? sunDirection = null; // Hedgehog space, pointing away from the sun
		var bounds = new BBox();
		foreach ( var name in archive.Names.Order( StringComparer.OrdinalIgnoreCase ) )
		{
			var stem = System.IO.Path.GetFileNameWithoutExtension( name );
			if ( name.EndsWith( ".terrain-group", StringComparison.OrdinalIgnoreCase ) && !Hidden( archive.Path, stem ) )
			{
				var go = new GameObject( true, stem );
				var renderer = go.AddComponent<ModelRenderer>();
				renderer.Model = Model.Load( $"mount://{Host.Ident}/{archive.Path}/{stem}.vmdl" );
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off; // its shadows are baked into the GI
				bounds = bounds.Size.IsNearlyZero() ? renderer.Model.Bounds : bounds.AddBBox( renderer.Model.Bounds );
			}
			else if ( sun < 0 && name.EndsWith( ".light", StringComparison.OrdinalIgnoreCase ) && Host.Read( archive, name ) is { } data )
			{
				// { u32 type, vec3 direction or position, vec3 colour, ... }; type 0 is the directional sun. Omni lights
				// are skipped: the GI and light field already contain them.
				var light = new Mirage( data );
				if ( light.I32( light.Root ) != 0 ) continue;
				var go = new GameObject( true, stem );
				sunDirection = light.Vec3( light.Root + 4 );
				go.WorldRotation = Rotation.LookAt( ModelLoader.Convert( sunDirection.Value ) );
				var color = light.Vec3( light.Root + 16 );
				var directional = go.AddComponent<DirectionalLight>();
				directional.LightColor = new Color( color.x, color.y, color.z );
				directional.BakeLightIndex = sun = SunIndex;
				directional.Shadows = true;
				directional.MixedShadows = true;
				directional.FogMode = Light.FogInfluence.Disabled;
			}
		}

		// Fog and collision live in the stage's #stage.ar.
		var stage = archive.Path[(archive.Path.LastIndexOf( '/' ) + 1)..];
		if ( Host.FindArchive( "#" + stage ) is { } settings )
		{
			if ( settings.TryRead( "SceneEffect.prm.xml" ) is { } effects )
			{
				try { AddFog( effects, sunDirection ); }
				catch ( Exception e ) { Log.Warning( $"{stage}: no fog, SceneEffect.prm.xml couldn't be read: {e.Message}" ); }
			}
			var terrain = settings.TryRead( "Terrain.stg.xml" ) is { } xml ? System.Text.Encoding.UTF8.GetString( xml ) : "";
			var effectXml = settings.TryRead( "SceneEffect.prm.xml" ) is { } fx ? System.Text.Encoding.UTF8.GetString( fx ) : "";
			float Effect( string name, float fallback ) =>
				System.Text.RegularExpressions.Regex.Match( effectXml, $@"<CFxSceneRenderer::{name}>\s*([^<]+?)\s*</" ) is { Success: true } m
				&& float.TryParse( m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v ) ? v : fallback;
			float skyFollowY = Effect( "m_skyFollowUpRatioY", 1 ), skyIntensity = Effect( "m_skyIntensityScale", 1 );

			// <Sky><Model>cpz_sky0</Model><Model>cpz_sky1</Model></Sky>: domes, sometimes another stage's;
			// hedgehog.shader keeps them around the camera.
			var sky = System.Text.RegularExpressions.Regex.Match( terrain, @"<Sky>(.*?)</Sky>", System.Text.RegularExpressions.RegexOptions.Singleline ).Groups[1].Value;
			foreach ( System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches( sky, @"<Model>\s*([^<]+?)\s*</" ) )
			{
				var model = match.Groups[1].Value;
				if ( Host.Locate( archive, model + ".model" ) is not { } source )
				{
					Log.Warning( $"{stage}: sky {model}.model is missing" );
					continue;
				}
				var renderer = new GameObject( true, model ).AddComponent<ModelRenderer>();
				renderer.Model = Model.Load( $"mount://{Host.Ident}/{source.Path}/{model}.vmdl" );
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
				// How much of the camera's height the dome follows (ghz200: none, its sea horizon stays put), and its brightness.
				renderer.Attributes.Set( "HedgehogSkyFollowY", skyFollowY );
				renderer.Attributes.Set( "HedgehogSkyIntensity", skyIntensity );
			}

			if ( FindStart( Host, settings, terrain ) is { } start )
				new GameObject( true, "start" ) { WorldPosition = start.Position, WorldRotation = start.Rotation }.AddComponent<SpawnPoint>();

			// The set data (setdata_base.set.xml and its siblings): particle effects (SetParticle), and the objects and
			// enemies there are prefabs for.
			int placed = 0;
			foreach ( var set in settings.Names.Where( n => n.EndsWith( ".set.xml", StringComparison.OrdinalIgnoreCase ) ) )
			{
				if ( settings.TryRead( set ) is not { } setData ) continue;
				var setXml = System.Text.Encoding.UTF8.GetString( setData );
				Glitter.Place( Host, archive, setXml );
				placed += SetObjects.Place( Host, setXml );
			}
			Log.Info( $"{stage}: {placed} set objects" );

			// Terrain.stg.xml names the stage's rigid bodies, sometimes several: <RigidBodyContainer>cpz200</...>,
			// <RigidBodyContainer>cpz200add_col</...>. Each is a .phy.hkx, usually in #stage.ar.
			foreach ( System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches( terrain, @"<RigidBodyContainer>\s*([^<]+?)\s*</" ) )
			{
				var container = match.Groups[1].Value;
				if ( Host.Locate( settings, container + ".phy.hkx" ) is not { } source )
				{
					Log.Warning( $"{stage}: rigid body container {container}.phy.hkx is missing" );
					continue;
				}
				var go = new GameObject( true, container ) { IsStatic = true };
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = Model.Load( $"mount://{Host.Ident}/{source.Path.TrimStart( '#' )}/{container}.vmdl" );
				collider.Static = true;
			}

			// Grind rails: solid along the stage's grind splines (stage.path.xml and its siblings).
			foreach ( var paths in settings.Names.Where( n => n.EndsWith( ".path.xml", StringComparison.OrdinalIgnoreCase ) ) )
			{
				var rails = Model.Load( $"mount://{Host.Ident}/{settings.Path.TrimStart( '#' )}/{paths[..^".path.xml".Length]}_rails.vmdl" );
				if ( rails is null || rails.IsError || rails.Physics is null ) continue;
				var go = new GameObject( true, "rails " + paths[..^".path.xml".Length] ) { IsStatic = true };
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = rails;
				collider.Static = true;
			}
		}

		// One reflection probe for the whole stage, captured once from above its middle, so the sky and the
		// stage's surroundings show up in reflections anywhere.
		if ( !bounds.Size.IsNearlyZero() )
		{
			var go = new GameObject( false, "envmap" ) { WorldPosition = bounds.Center + Vector3.Up * bounds.Size.z * 0.25f };
			var probe = go.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			probe.Projection = SceneCubemap.ProjectionMode.Sphere;
			probe.Bounds = new BBox( bounds.Mins - go.WorldPosition, bounds.Maxs - go.WorldPosition );
			probe.Resolution = EnvmapProbe.CubemapResolution.Medium;
			probe.ZNear = 16;
			probe.ZFar = bounds.Size.Length;
			probe.MultiBounce = false;
			go.Enabled = true;
		}

		if ( archive.Names.Contains( "light-field.lft" ) && Host.Read( archive, "light-field.lft" ) is { } field )
		{
			var root = new GameObject( false, "light field" );
			int volumes = LightField.Build( new Mirage( field ), root, sun, $"hedgehog/{Host.Ident}/{archive.Path}" );
			root.Enabled = true;
			Log.Info( $"{archive.Path}: {volumes} light field probe volumes" );
		}
	}

	// Terrain groups the stage shouldn't show. ponytail: by hand, one known case.
	static bool Hidden( string stage, string group ) =>
		stage.Contains( "ghz", StringComparison.OrdinalIgnoreCase ) && group.Equals( "tg-0400", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Where the player starts: Stage.stg.xml's <Sonic><Position>…</Position><Yaw>90</Yaw><Start><Mode/><Speed/><Time/>.
	/// Yaw turns about Hedgehog's +Y from +Z, which Convert's axis rotation makes s&amp;box's yaw about +Z from +X. Some
	/// starts are mid-move: a Dash (ssz200 dashes 50 m/s for 5 s out of its opening cutscene) begins in the air, so with no
	/// ground under the point the start follows its own heading until there is, and failing that takes the nearest ground.
	/// </summary>
	internal static (Vector3 Position, Rotation Rotation, string Why)? FindStart( GenerationsMount host, Archive settings, string terrain )
	{
		if ( Start( settings ) is not var (point, rotation, dash) ) return null;

		// Its collision, read straight from the files: the scene being built has no live physics to trace.
		var files = System.Text.RegularExpressions.Regex.Matches( terrain, @"<RigidBodyContainer>\s*([^<]+?)\s*</" )
			.Select( m => host.Read( settings, m.Groups[1].Value + ".phy.hkx" ) ).Where( d => d is not null ).ToList();
		if ( files.Count == 0 ) return (point, rotation, "no collision to check");
		var probe = new GroundProbe( files );
		float m = ModelLoader.Scale, reach = 10 * m, above = 1 * m;
		Vector3 Stand( Vector3 ground ) => ground + Vector3.Up * 4;

		if ( probe.Down( point + Vector3.Up * above, reach ) is { } here ) return (Stand( here ), rotation, "on its start");
		for ( float d = 2 * m; d <= dash + 200 * m; d += 2 * m )
			if ( probe.Down( point + rotation.Forward * d + Vector3.Up * above, reach ) is { } ahead )
				return (Stand( ahead ), rotation, $"{d / m:0} m along its heading");

		// Its act's mission stages share its terrain and often start where its opening lands (ssz201 for ssz200): the
		// nearest of their starts with ground under it.
		var stage = settings.Path.TrimStart( '#' );
		if ( stage.Length >= 5 )
		{
			var sibling = Enumerable.Range( 0, 10 ).Select( i => host.FindArchive( $"#{stage[..5]}{i}" ) )
				.Where( a => a is not null && a != settings ).Select( a => (Name: a.Path, Start: Start( a )) )
				.Where( x => x.Start is not null && probe.Down( x.Start.Value.Point + Vector3.Up * above, reach ) is not null )
				.OrderBy( x => x.Start.Value.Point.Distance( point ) ).FirstOrDefault();
			if ( sibling.Start is var (at, facing, _) && probe.Down( at + Vector3.Up * above, reach ) is { } ground )
				return (Stand( ground ), facing, $"{sibling.Name}'s start");
		}

		for ( float r = 2 * m; r <= 200 * m; r += 2 * m )
			for ( int i = 0; i < 24; i++ )
			{
				var offset = Rotation.FromYaw( i * 15 ).Forward * r;
				if ( probe.Down( point + offset + Vector3.Up * above, 50 * m ) is { } near )
					return (Stand( near ), rotation, $"nearest ground {r / m:0} m off");
			}
		return (point, rotation, "no ground found");
	}

	// Stage.stg.xml's <Sonic>: position, facing, and how far its start dash carries (Speed x Time), comments stripped.
	static (Vector3 Point, Rotation Rotation, float Dash)? Start( Archive settings )
	{
		if ( settings.TryRead( "Stage.stg.xml" ) is not { } xml ) return null;
		var text = System.Text.RegularExpressions.Regex.Replace( System.Text.Encoding.UTF8.GetString( xml ), "<!--.*?-->", "", System.Text.RegularExpressions.RegexOptions.Singleline );
		var sonic = System.Text.RegularExpressions.Regex.Match( text, "<Sonic>(.*?)</Sonic>", System.Text.RegularExpressions.RegexOptions.Singleline ).Groups[1].Value;
		float Get( string pattern, float fallback ) =>
			System.Text.RegularExpressions.Regex.Match( sonic, pattern, System.Text.RegularExpressions.RegexOptions.Singleline ) is { Success: true } m
			&& float.TryParse( m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v ) ? v : fallback;
		var position = System.Text.RegularExpressions.Regex.Match( sonic, @"<Position>\s*<x>([^<]+)</x>\s*<y>([^<]+)</y>\s*<z>([^<]+)</z>" );
		if ( !position.Success ) return null;
		float P( int group ) => float.Parse( position.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture );
		return (ModelLoader.Convert( new Vector3( P( 1 ), P( 2 ), P( 3 ) ) ) * ModelLoader.Scale, Rotation.FromYaw( Get( @"<Yaw>([^<]+)</Yaw>", 0 ) ),
			Get( @"<Speed>([^<]+)</Speed>", 0 ) * Get( @"<Time>([^<]+)</Time>", 0 ) * ModelLoader.Scale);
	}

	/// <summary>
	/// SceneEffect.prm.xml's light scattering, as BlueBlur's RenderDirectorSceneEffect uploads it and Default.wvu /
	/// Common_d.wpu apply it per vertex over view depth d (metres):
	/// T = exp( -scale * (ray + mie) * saturate( (d - near) / (far - near) ) ),
	/// colour = surface * T + ms_Color * (1 - T) * inScatter * P( cos ) / (ray + mie), with P the Rayleigh + Henyey-Greenstein
	/// phase of the angle between the sun and the eye. s&amp;box's exponential fog gives the same T exactly; its colour can't
	/// vary with that angle, so P is averaged over level view directions. The game's lobe peaks away from the sun, where
	/// s&amp;box's sun glow can't go, so that stays off.
	/// </summary>
	static void AddFog( byte[] xml, Vector3? sun )
	{
		// Not well-formed XML (element names like CFxSceneRenderer::m_skyFollowUpRatioY), so values are read by tag.
		var text = System.Text.Encoding.UTF8.GetString( xml );
		int scattering = text.IndexOf( "<LightScattering>", StringComparison.Ordinal );
		if ( scattering < 0 ) return;
		float Get( string name, float fallback )
		{
			var match = System.Text.RegularExpressions.Regex.Match( text[scattering..], $@"<{System.Text.RegularExpressions.Regex.Escape( name )}>\s*([^<]+?)\s*</" );
			return match.Success && float.TryParse( match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v ) ? v : fallback;
		}

		// Fallbacks are CEffectLightScattering's defaults.
		float far = Get( "ms_FarNearScale.x", 700 ), near = Get( "ms_FarNearScale.y", 60 ), scale = Get( "ms_FarNearScale.z", 9.1f );
		float inScatter = Get( "ms_FarNearScale.w", 50 );
		float rayleigh = Get( "ms_Ray_Mie_Ray2_Mie2.x", 0.1f ), mie = Get( "ms_Ray_Mie_Ray2_Mie2.y", 0.01f ), g = Get( "ms_G", 0.7f );
		float beta = rayleigh + mie, tau = scale * beta;
		if ( tau <= 0 || far <= near ) return;

		float Phase( float c ) => 3 * rayleigh / (16 * MathF.PI) * (1 + c * c)
			+ (g < 1 ? mie / (4 * MathF.PI) * (1 - g) * (1 - g) / MathF.Pow( MathF.Abs( 1 + g * g - 2 * g * c ), 1.5f ) : 0);
		float level = sun is { } l && l.Length > 0 ? MathF.Sqrt( l.x * l.x + l.z * l.z ) / l.Length : 1; // cos( sun elevation ), Y up
		float phase = 0;
		for ( int i = 0; i < 64; i++ )
			phase += Phase( level * MathF.Cos( i * MathF.Tau / 64 ) ) / 64;

		var go = new GameObject( false, "fog" ) { IsStatic = true };
		var fog = go.AddComponent<Fog>();
		fog.Mode = Sandbox.Rendering.FogMode.Exponential;
		fog.DistanceMetric = Sandbox.Rendering.FogDistanceMetric.ViewDepth;
		fog.StartDistance = near * ModelLoader.Scale;
		fog.AttenuationDistance = (far - near) / tau * ModelLoader.Scale;
		fog.MaximumOpacity = 1 - MathF.Exp( -tau ); // reached exactly at far, where the game's ramp saturates
		fog.ColorSource = FogColorSource.Constant;
		fog.Color = new Color( Get( "ms_Color.x", 1 ), Get( "ms_Color.y", 1 ), Get( "ms_Color.z", 1 ) );
		fog.ColorScale = inScatter * phase / beta;
		fog.SunLightingEnabled = false;
		fog.SkyAffect = 0; // the game never fogs its sky shaders
		go.Enabled = true;
	}
}
