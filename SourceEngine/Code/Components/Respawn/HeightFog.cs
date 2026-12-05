using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Sandbox.Rendering;

namespace Source1;

/// <summary>
/// Preparsed Respawn brush/trigger volume (AABB plus optional convex brush planes) for zero-allocation camera tests.
/// </summary>
internal sealed class RespawnEntityVolume
{
	private readonly Vector3 _origin, _mins, _maxs;
	private readonly Rotation _inverse = Rotation.Identity;
	private readonly Vector4[][] _brushes = [];

	internal bool IsValid { get; }

	internal RespawnEntityVolume( IReadOnlyDictionary<string, string> entity )
	{
		if ( !TryReadVector( entity, "origin", out _origin )
			|| !TryReadVector( entity, "*trigger_bounds_mins", out _mins )
			|| !TryReadVector( entity, "*trigger_bounds_maxs", out _maxs ) )
			return;

		if ( TryReadVector( entity, "angles", out var angles ) )
			_inverse = new Angles( angles.x, angles.y, angles.z ).ToRotation().Inverse;

		var brushes = new Dictionary<string, List<Vector4>>();
		foreach ( var (key, text) in entity )
		{
			if ( !key.StartsWith( "*trigger_brush_", StringComparison.Ordinal ) )
				continue;
			var parts = key.Split( '_' );
			if ( parts.Length != 5 || parts[3] != "plane" )
				continue;
			var numbers = ParseNumbers( text );
			if ( numbers.Length != 4 )
				return;
			if ( !brushes.TryGetValue( parts[2], out var planes ) )
				brushes[parts[2]] = planes = [];
			planes.Add( new Vector4( numbers[0], numbers[1], numbers[2], numbers[3] ) );
		}

		_brushes = brushes.Values.Select( planes => planes.ToArray() ).ToArray();
		IsValid = true;
	}

	internal bool Contains( Vector3 position )
	{
		if ( !IsValid )
			return false;
		var local = _inverse * (position - _origin);
		if ( !float.IsFinite( local.x ) || !float.IsFinite( local.y ) || !float.IsFinite( local.z )
			|| local.x < _mins.x || local.x > _maxs.x
			|| local.y < _mins.y || local.y > _maxs.y
			|| local.z < _mins.z || local.z > _maxs.z )
			return false;

		if ( _brushes.Length == 0 )
			return true;

		foreach ( var planes in _brushes )
		{
			var inside = true;
			foreach ( var p in planes )
			{
				if ( local.x * p.x + local.y * p.y + local.z * p.z > p.w + 0.001f )
				{
					inside = false;
					break;
				}
			}
			if ( inside )
				return true;
		}
		return false;
	}

	private static bool TryReadVector( IReadOnlyDictionary<string, string> entity, string key, out Vector3 value )
	{
		var numbers = entity.TryGetValue( key, out var text ) ? ParseNumbers( text ) : [];
		value = numbers.Length == 3 ? new Vector3( numbers[0], numbers[1], numbers[2] ) : default;
		return numbers.Length == 3;
	}

	private static float[] ParseNumbers( string text )
	{
		var parts = text.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
		var result = new float[parts.Length];
		for ( var i = 0; i < parts.Length; i++ )
		{
			if ( !float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i] ) || !float.IsFinite( result[i] ) )
				return [];
		}
		return result;
	}
}

/// <summary>Retail Respawn FogUnion parameters matching R2HeightFogConstants in r2_model.shader.</summary>
[StructLayout( LayoutKind.Sequential )]
internal readonly record struct RespawnFogParameters(
	Vector4 Density,
	Vector4 Color,
	Vector4 DirectionalColor,
	Vector4 Direction,
	Vector4 Height )
{
	internal void Apply( RenderAttributes attributes )
	{
		if ( attributes is null )
			return;
		attributes.SetData( "R2HeightFogConstants", this );
	}

	internal RespawnFogParameters WithMaxOpacity( float maxOpacity ) =>
		this with { Density = new Vector4( Density.x, Density.y, Density.z, MathF.Min( Density.w, Math.Clamp( maxOpacity, 0f, 1f ) ) ) };

	/// <summary>
	/// Shifts the fog height band relative to a 3D skybox camera's Z origin without scaling density by skyscale:
	/// Titanfall 2 vistas are already authored at ~1000-unit radii matching fog half-distances.
	/// </summary>
	internal RespawnFogParameters AtOriginZ( float originZ )
	{
		if ( Density.w <= 0f )
			return this;
		var zBottom = originZ + Height.x;
		var zTop = MathF.Max( zBottom + 0.001f, originZ + Height.y );
		return this with { Height = new Vector4( zBottom, zTop, 1f / (zTop - zBottom), 0f ) };
	}

	internal static RespawnFogParameters FromEntity( IReadOnlyDictionary<string, string> entity, float colorScale = 1f )
	{
		float ReadFloat( string name, float fallback ) =>
			entity.TryGetValue( name, out var text )
			&& float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value )
			&& float.IsFinite( value ) ? value : fallback;

		Vector3 ReadVector( string name, Vector3 fallback )
		{
			if ( !entity.TryGetValue( name, out var text ) )
				return fallback;
			var parts = text.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
			if ( parts.Length < 3 )
				return fallback;
			var values = new float[3];
			for ( var i = 0; i < 3; i++ )
			{
				if ( !float.TryParse( parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i] ) || !float.IsFinite( values[i] ) )
					return fallback;
			}
			return new Vector3( values[0], values[1], values[2] );
		}

		static float SrgbToLinear( float v ) => v <= 0.04045f ? v / 12.92f : MathF.Pow( (v + 0.055f) / 1.055f, 2.4f );
		static Vector3 LinearColor( Vector3 c ) => new(
			SrgbToLinear( Math.Clamp( c.x / 255f, 0f, 1f ) ),
			SrgbToLinear( Math.Clamp( c.y / 255f, 0f, 1f ) ),
			SrgbToLinear( Math.Clamp( c.z / 255f, 0f, 1f ) ) );

		var bottom = ReadFloat( "fogzbottom", 0f );
		var top = MathF.Max( bottom + 0.001f, ReadFloat( "fogztop", bottom + 1f ) );
		var fallbackHalf = ReadFloat( "fogend", 0f );
		var halfTop = ReadFloat( "foghalfdisttop", fallbackHalf );
		if ( halfTop <= 0f )
			halfTop = fallbackHalf;
		var halfBottom = ReadFloat( "foghalfdistbottom", halfTop );
		if ( halfBottom <= 0f )
			halfBottom = halfTop;
		var bottomDensity = halfBottom > 0f ? 1f / halfBottom : 0f;
		var topDensity = halfTop > 0f ? 1f / halfTop : 0f;
		var color = LinearColor( ReadVector( "fogcolor", new Vector3( 255f ) ) ) * MathF.Max( 0f, ReadFloat( "fogcolorstrength", 1f ) ) * colorScale;
		var directional = LinearColor( ReadVector( "fogdircolor", Vector3.Zero ) ) * MathF.Max( 0f, ReadFloat( "fogdircolorstrength", 0f ) ) * colorScale;
		var angles = ReadFloat( "use_angles", 0f ) != 0f ? ReadVector( "angles", Vector3.Zero ) : ReadVector( "fogangles", Vector3.Zero );
		// Entity angles point along incoming light; inscattering peaks looking toward its source.
		var direction = -new Angles( angles.x, angles.y, angles.z ).Forward;
		var cosine = MathF.Cos( Math.Clamp( ReadFloat( "fogdirhalfangle", 90f ), 0.01f, 180f ) * MathF.PI / 180f );
		var opacity = Math.Clamp( ReadFloat( "fogdensity", ReadFloat( "fogmaxdensity", 1f ) ), 0f, 1f );
		if ( entity.TryGetValue( "fogenable", out var enabled )
			&& (enabled == "0" || enabled.Equals( "false", StringComparison.OrdinalIgnoreCase )) )
			opacity = 0f;

		return new RespawnFogParameters(
			new Vector4( bottomDensity, topDensity, topDensity - bottomDensity, opacity ),
			new Vector4( color, -MathF.Max( 0f, ReadFloat( "fogdistoffset", ReadFloat( "fogstart", 0f ) ) ) ),
			new Vector4( directional, cosine ),
			new Vector4( direction, 1f / MathF.Max( 0.00001f, 1f - cosine ) ),
			new Vector4( bottom, top, 1f / (top - bottom), 0f ) );
	}
}

/// <summary>
/// Evaluates Titanfall 2's env_fog_controller fallback and priority-ordered fog_volume brushes,
/// uploading R2HeightFogConstants for r2_model.shader each frame.
/// </summary>
[Hide]
public sealed class RespawnHeightFog : Component, Component.ExecuteInEditor, Component.DontExecuteOnServer
{
	[Property, Hide] public string EncodedEntities { get; set; }
	[Property, Hide] public float ColorScale { get; set; } = 1f;
	[Property, Hide] public Vector4 Density { get; set; }
	[Property, Hide] public Vector4 FogColor { get; set; }
	[Property, Hide] public Vector4 DirectionalColor { get; set; }
	[Property, Hide] public Vector4 Direction { get; set; }
	[Property, Hide] public Vector4 Height { get; set; }

	private Dictionary<string, string> _fallback;
	private (RespawnEntityVolume Shape, Dictionary<string, string> Controller)[] _volumes;
	private Dictionary<string, string> _current;
	private bool _initialized;

	internal RespawnFogParameters Parameters => new( Density, FogColor, DirectionalColor, Direction, Height );

	internal void Configure( IReadOnlyList<Dictionary<string, string>> entities, float colorScale = 1f )
	{
		ColorScale = colorScale;
		var relevant = entities.Where( e =>
			string.Equals( e.GetValueOrDefault( "classname" ), "env_fog_controller", StringComparison.OrdinalIgnoreCase )
			|| string.Equals( e.GetValueOrDefault( "classname" ), "fog_volume", StringComparison.OrdinalIgnoreCase ) ).ToArray();
		EncodedEntities = JsonSerializer.Serialize( relevant );
		Restore();
		SelectForView();
		Apply();
	}

	protected override void OnEnabled()
	{
		Restore();
		SelectForView();
		Apply();
	}

	protected override void OnPreRender()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer )
			return;
		SelectForView();
		Apply();
	}

	protected override void OnDisabled()
	{
		default( RespawnFogParameters ).Apply( Scene?.RenderAttributes );
	}

	internal static Dictionary<string, string> SelectDefaultController(
		IReadOnlyList<Dictionary<string, string>> entities,
		Vector3 samplePosition )
	{
		var controllers = entities
			.Where( e => string.Equals( e.GetValueOrDefault( "classname" ), "env_fog_controller", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		if ( controllers.Length == 0 )
			return null;

		var volumes = BuildVolumes( entities, controllers );
		foreach ( var (shape, controller) in volumes )
		{
			if ( shape.Contains( samplePosition ) )
				return controller;
		}
		return SelectFallbackController( controllers );
	}

	private static Dictionary<string, string> SelectFallbackController( Dictionary<string, string>[] controllers )
	{
		Dictionary<string, string> master = null;
		foreach ( var controller in controllers )
		{
			if ( int.TryParse( controller.GetValueOrDefault( "spawnflags" ), out var flags ) && (flags & 1) != 0 )
				master = controller;
		}
		if ( master is not null )
			return master;

		// Maps like mp_wargames put intro dropship fog controllers before env_fog_controller_1 with spawnflags 0.
		return controllers.FirstOrDefault( c =>
			c.GetValueOrDefault( "targetname" ) is not { } name
			|| !name.Contains( "intro", StringComparison.OrdinalIgnoreCase ) )
			?? controllers.FirstOrDefault();
	}

	private static (RespawnEntityVolume Shape, Dictionary<string, string> Controller)[] BuildVolumes(
		IReadOnlyList<Dictionary<string, string>> entities,
		Dictionary<string, string>[] controllers ) => entities
			.Where( e => string.Equals( e.GetValueOrDefault( "classname" ), "fog_volume", StringComparison.OrdinalIgnoreCase ) )
			.OrderByDescending( e => int.TryParse( e.GetValueOrDefault( "priority" ), out var priority ) ? priority : 0 )
			.Select( e =>
			{
				var target = e.GetValueOrDefault( "target" );
				var matched = string.IsNullOrEmpty( target ) ? null : controllers.FirstOrDefault( c =>
					string.Equals( c.GetValueOrDefault( "targetname" ), target, StringComparison.OrdinalIgnoreCase ) );
				return (new RespawnEntityVolume( e ), matched);
			} )
			.Where( pair => pair.Item1.IsValid && pair.Item2 is not null )
			.ToArray();

	private void Restore()
	{
		if ( _volumes is not null || string.IsNullOrEmpty( EncodedEntities ) )
			return;
		var entities = JsonSerializer.Deserialize<Dictionary<string, string>[]>( EncodedEntities ) ?? [];
		var controllers = entities
			.Where( e => string.Equals( e.GetValueOrDefault( "classname" ), "env_fog_controller", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		_fallback = SelectFallbackController( controllers );
		_volumes = BuildVolumes( entities, controllers );
		_initialized = false;
	}

	internal void SelectForView()
	{
		Restore();
		var position = Scene?.Camera is { IsValid: true } camera ? camera.WorldPosition : Vector3.Zero;
		var selected = _fallback;
		if ( _volumes is not null )
		{
			foreach ( var (shape, controller) in _volumes )
			{
				if ( shape.Contains( position ) )
				{
					selected = controller;
					break;
				}
			}
		}

		if ( _initialized && ReferenceEquals( selected, _current ) )
			return;
		_initialized = true;
		_current = selected;
		var parameters = selected is null ? default : RespawnFogParameters.FromEntity( selected, ColorScale );
		Density = parameters.Density;
		FogColor = parameters.Color;
		DirectionalColor = parameters.DirectionalColor;
		Direction = parameters.Direction;
		Height = parameters.Height;
	}

	private void Apply() => Parameters.Apply( Scene?.RenderAttributes );
}
