using Sandbox.Mounting;
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace HedgehogEngine;

/// <summary>
/// Glitter, Generations' particle system, translated onto s&amp;box particles. Effects (.gte) and particle materials
/// (.gtm) are BIXF binary XML. An effect holds emitters, each emitting one or more of its particle definitions;
/// every emitter/particle pair becomes a GameObject with a <see cref="ParticleEffect"/>, a <see cref="GlitterEmitter"/>
/// and a sprite renderer drawing the material's .sprite. Times are frames at 60 fps, distances Hedgehog metres.
/// </summary>
static class Glitter
{
	static readonly Sandbox.Diagnostics.Logger Log = new( "Glitter" );

	public sealed class Node
	{
		public string Name;
		public readonly Dictionary<string, string> Attributes = new();
		public readonly List<Node> Children = new();

		public Node this[string name] => Children.FirstOrDefault( c => c.Name == name );
		public IEnumerable<Node> All( string name ) => Children.Where( c => c.Name == name );
		public string Text( string name, string attribute = "Value" ) => this[name]?.Attributes.GetValueOrDefault( attribute );
		public float Float( string name, string attribute = "Value", float fallback = 0 ) => Number( Text( name, attribute ), fallback );
		public float Own( string attribute, float fallback = 0 ) => Number( Attributes.GetValueOrDefault( attribute ), fallback );
		public Vector3 Vector( string name, float fallback = 0 ) => new( Float( name, "X", fallback ), Float( name, "Y", fallback ), Float( name, "Z", fallback ) );
		public Color Color( string name ) => new( Float( name, "R", 1 ), Float( name, "G", 1 ), Float( name, "B", 1 ), Float( name, "A", 1 ) );

		// Older files store every number as text.
		static float Number( string text, float fallback ) =>
			float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;
	}

	/// <summary>SonicGenerations.exe, which holds the name tables BIXF tokens index. Set when the mount initializes.</summary>
	internal static Func<byte[]> Executable { set => tables = new( () => ReadTables( value() ) ); }
	static Lazy<(string[] Names, string[] Enums)> tables;

	// Element/attribute names and enum values: two arrays of char pointers in the Steam exe's read-only data.
	static (string[], string[]) ReadTables( byte[] exe )
	{
		int U16( int at ) => BinaryPrimitives.ReadUInt16LittleEndian( exe.AsSpan( at ) );
		uint U32( int at ) => BinaryPrimitives.ReadUInt32LittleEndian( exe.AsSpan( at ) );

		int pe = (int)U32( 0x3C );
		uint imageBase = U32( pe + 0x34 );
		int Offset( uint address )
		{
			uint rva = address - imageBase;
			for ( int i = 0, section = pe + 24 + U16( pe + 20 ); i < U16( pe + 6 ); i++, section += 40 )
				if ( rva - U32( section + 12 ) < U32( section + 16 ) ) // { ..., u32 address at +12, rawSize, rawOffset }
					return (int)(rva - U32( section + 12 ) + U32( section + 20 ));
			throw new InvalidDataException( $"SonicGenerations.exe has nothing at 0x{address:X8}; only the Steam version is supported." );
		}

		string[] Table( uint address, int count ) => Enumerable.Range( 0, count ).Select( i =>
		{
			int text = Offset( U32( Offset( address ) + i * 4 ) );
			return System.Text.Encoding.ASCII.GetString( exe, text, Array.IndexOf( exe, (byte)0, text ) - text );
		} ).ToArray();

		var names = Table( 0x01807400, 104 );
		var enums = Table( 0x018075A0, 81 );
		if ( names[0] != "X" || enums[0] != "Box" )
			throw new InvalidDataException( $"SonicGenerations.exe doesn't have Glitter's name tables where expected; only the Steam version is supported." );
		return (names, enums);
	}

	/// <summary>
	/// BIXF: "BIXF", u32 1, u32 token bytes, u32 string bytes, u32 string count; tokens, then NUL-separated strings
	/// (three empty header strings first). A token's top three bits say end element (0), start element (1),
	/// attribute name (2) or value (3). Names and string values index the exe's tables when bit 3 is set, else the
	/// file's strings, by the next (b &amp; 7) little-endian bytes; values with bit 4 set are binary numbers of type b &amp; 15.
	/// </summary>
	public static Node Read( byte[] d )
	{
		if ( d.Length < 0x14 || d[0] != 'B' || d[1] != 'I' || d[2] != 'X' || d[3] != 'F' )
			throw new InvalidDataException( "Not a BIXF file." );
		int end = 0x14 + BinaryPrimitives.ReadInt32LittleEndian( d.AsSpan( 8 ) );

		// Shift-JIS names in a few files; Latin-1 keeps them byte-exact, which is all name matching needs.
		var strings = new List<string>();
		for ( int at = end; at < d.Length; )
		{
			int nul = Array.IndexOf( d, (byte)0, at );
			if ( nul < 0 ) nul = d.Length;
			strings.Add( System.Text.Encoding.Latin1.GetString( d, at, nul - at ) );
			at = nul + 1;
		}

		int p = 0x14;
		string Lookup( byte b, string[] table )
		{
			int index = 0;
			for ( int i = 0; i < (b & 7); i++ ) index |= d[p++] << (8 * i);
			return (b & 8) != 0 ? table[index] : strings[index + 3];
		}
		string Binary( int type )
		{
			var s = d.AsSpan( p );
			var (value, size) = type switch
			{
				0 => (((sbyte)d[p]).ToString(), 1),
				1 => (d[p].ToString(), 1),
				2 => (BinaryPrimitives.ReadInt16LittleEndian( s ).ToString(), 2),
				3 => (BinaryPrimitives.ReadUInt16LittleEndian( s ).ToString(), 2),
				4 => (BinaryPrimitives.ReadInt32LittleEndian( s ).ToString(), 4),
				5 => (BinaryPrimitives.ReadUInt32LittleEndian( s ).ToString(), 4),
				6 => (BinaryPrimitives.ReadSingleLittleEndian( s ).ToString( "R", CultureInfo.InvariantCulture ), 4),
				7 => (BinaryPrimitives.ReadInt64LittleEndian( s ).ToString(), 8),
				8 => (BinaryPrimitives.ReadUInt64LittleEndian( s ).ToString(), 8),
				9 => (BinaryPrimitives.ReadDoubleLittleEndian( s ).ToString( "R", CultureInfo.InvariantCulture ), 8),
				_ => throw new InvalidDataException( $"Unknown BIXF value type {type}." ),
			};
			p += size;
			return value;
		}

		var stack = new Stack<Node>();
		stack.Push( new Node() );
		string attribute = null;
		while ( p < end )
		{
			byte b = d[p++];
			switch ( b >> 5 )
			{
				case 0:
					var closed = stack.Pop();
					if ( stack.Count == 1 ) return closed;
					break;
				case 1:
					var node = new Node { Name = Lookup( b, tables.Value.Names ) };
					stack.Peek().Children.Add( node );
					stack.Push( node );
					break;
				case 2:
					attribute = Lookup( b, tables.Value.Names );
					break;
				case 3:
					var value = (b & 0x10) != 0 ? Binary( b & 15 ) : Lookup( b, tables.Value.Enums );
					if ( attribute is not null ) stack.Peek().Attributes[attribute] = value;
					attribute = null;
					break;
				default:
					throw new InvalidDataException( $"Unknown BIXF token 0x{b:X2}." );
			}
		}
		throw new InvalidDataException( "BIXF document never closes." );
	}

	/// <summary>Sprite origins for Glitter's PivotPosition, which names the quad's corner or edge at the particle.</summary>
	public static readonly (string Name, Vector2 Origin)[] Pivots =
	[
		("TopLeft", new( 0, 0 )), ("TopCenter", new( 0.5f, 0 )), ("TopRight", new( 1, 0 )),
		("MiddleLeft", new( 0, 0.5f )), ("MiddleCenter", new( 0.5f, 0.5f )), ("MiddleRight", new( 1, 0.5f )),
		("BottomLeft", new( 0, 1 )), ("BottomCenter", new( 0.5f, 1 )), ("BottomRight", new( 1, 1 )),
	];

	/// <summary>
	/// The SetParticle objects in a stage's .set.xml: { EffectName, Position, Rotation (quaternion), EffecScale,
	/// EffColScaleR/G/B/A }, each an effect placed in the stage.
	/// </summary>
	public static void Place( GenerationsMount host, Archive near, string setXml )
	{
		foreach ( Match match in Regex.Matches( setXml, @"<SetParticle>(.*?)</SetParticle>", RegexOptions.Singleline ) )
		{
			var block = match.Groups[1].Value;
			string Tag( string text, string name ) => Regex.Match( text, $@"<{name}>\s*([^<]*?)\s*</{name}>" ) is { Success: true } m ? m.Groups[1].Value : null;
			float F( string text, string name, float fallback = 0 ) =>
				float.TryParse( Tag( text, name ), NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;
			string Group( string name ) => Regex.Match( block, $@"<{name}>(.*?)</{name}>", RegexOptions.Singleline ).Groups[1].Value;

			var name = Tag( block, "EffectName" );
			if ( string.IsNullOrEmpty( name ) ) continue;
			var position = Group( "Position" );
			var rotation = Group( "Rotation" );
			var go = new GameObject( true, name )
			{
				WorldPosition = ModelLoader.Convert( new Vector3( F( position, "x" ), F( position, "y" ), F( position, "z" ) ) ) * ModelLoader.Scale,
				WorldRotation = new Rotation( F( rotation, "z" ), F( rotation, "x" ), F( rotation, "y" ), F( rotation, "w", 1 ) ),
			};
			var tint = new Color( F( block, "EffColScaleR", 1 ), F( block, "EffColScaleG", 1 ), F( block, "EffColScaleB", 1 ), F( block, "EffColScaleA", 1 ) );
			// ponytail: EffectScaleX/Y/Z are 1 everywhere checked; only the uniform EffecScale is applied.
			Spawn( host, near, name, go, F( block, "EffecScale", 1 ), tint );
		}
	}

	/// <summary>
	/// Builds effect <paramref name="name"/>.gte under <paramref name="parent"/>, looping as stage effects do, or once
	/// when <paramref name="oneShot"/>. Returns its root and how long a single run lasts with its particles, in seconds.
	/// </summary>
	public static (GameObject Root, float Seconds) Spawn( GenerationsMount host, Archive near, string name, GameObject parent, float scale, Color tint, bool oneShot = false )
	{
		if ( host.Locate( near, name + ".gte" ) is not { } archive )
		{
			Log.Warning( $"Missing particle effect {name}.gte (referenced from {near?.Path})" );
			return default;
		}
		var effect = Read( archive.Read( name + ".gte" ) );
		var root = new GameObject( true, "effect" ) { Parent = parent };
		root.LocalPosition = Position( effect.Vector( "Translation" ), scale );
		root.LocalRotation = Euler( effect.Vector( "Rotation" ) );

		var particles = effect.All( "Particle" ).GroupBy( p => p.Attributes.GetValueOrDefault( "Name" ) ?? "" ).ToDictionary( g => g.Key, g => g.First() );
		foreach ( var emitter in effect.All( "Emitter" ) )
		{
			foreach ( var reference in emitter.All( "Particle" ) )
			{
				if ( particles.GetValueOrDefault( reference.Attributes.GetValueOrDefault( "Name" ) ?? "" ) is { } particle )
					AddParticle( host, archive, root, effect, emitter, particle, scale, tint );
			}
		}

		foreach ( var emitter in root.GetComponentsInChildren<GlitterEmitter>() )
			emitter.OneShot = oneShot;
		float particleLife = particles.Values.Select( p => p.Float( "LifeTime", fallback: 60 ) ).DefaultIfEmpty( 60 ).Max();
		return (root, (Math.Max( effect.Float( "LifeTime", fallback: 60 ), 1 ) + particleLife) / 60);
	}

	static void AddParticle( GenerationsMount host, Archive archive, GameObject root, Node effect, Node emitter, Node particle, float scale, Color tint )
	{
		var materialName = particle.Text( "Material" ) ?? "";
		if ( host.Locate( archive, materialName + ".gtm" ) is not { } source )
		{
			Log.Warning( $"Missing particle material {materialName}.gtm (referenced from {archive.Path})" );
			return;
		}
		var material = Read( source.Read( materialName + ".gtm" ) );

		// ponytail: quads and loci (95% of particles). Meshes would need ParticleModelRenderer; deformation materials
		// distort the screen behind them, which sprites can't.
		var type = particle.Attributes.GetValueOrDefault( "Type" ) ?? "Quad";
		if ( type is "Mesh" or "Line" ) return;
		if ( material["Shader"]?.Attributes.GetValueOrDefault( "Name" )?.StartsWith( "Deformation", StringComparison.Ordinal ) == true ) return;

		int flags = (int)particle.Float( "Flags" ), emitterFlags = (int)emitter.Float( "Flags" );
		float life = Math.Max( particle.Float( "LifeTime", fallback: 60 ), 1 );
		float emitterScale = emitter["Scaling"] is null ? 1 : emitter.Float( "Scaling", "X", 1 );
		float units = ModelLoader.Scale * scale * emitterScale; // inches per Hedgehog metre in this emitter

		var go = new GameObject( true, $"{emitter.Attributes.GetValueOrDefault( "Name" )} {particle.Attributes.GetValueOrDefault( "Name" )}" ) { Parent = root };
		go.LocalPosition = Position( emitter.Vector( "Translation" ), scale );
		go.LocalRotation = Euler( emitter.Vector( "Rotation" ) );

		var fx = go.AddComponent<ParticleEffect>();
		fx.MaxParticles = Math.Max( 1, (int)particle.Float( "MaxCount", fallback: 100 ) );
		fx.Lifetime = life / 60;
		fx.LocalSpace = (flags & 0x84) != 0 ? 1 : 0; // emitter-local, drawn with the emitter's matrix

		// Gravity plus external acceleration, in metres per second², in the emitter's space for local particles.
		var accel = particle.Vector( "GravitationalAccel" ) + particle.Vector( "ExternalAccel" );
		if ( !accel.IsNearZeroLength )
		{
			fx.Force = true;
			fx.ForceDirection = ModelLoader.Convert( accel ) * units;
			fx.ForceSpace = (flags & 0x84) != 0 ? ParticleEffect.SimulationSpace.Local : ParticleEffect.SimulationSpace.World;
		}

		// Size is the quad's full width in metres, where a particle sprite's Size is its half width; only flag 0x40
		// scales it with the emitter.
		float size = particle.Float( "Size", "X" ), sizeRandom = particle.Float( "SizeRandom", "X" );
		float sizeUnits = ModelLoader.Scale * 0.5f * ((flags & 0x40) != 0 ? scale * emitterScale : 1);
		fx.ApplyShape = true;
		fx.InitialScale = new ParticleFloat( Math.Max( 0, size - sizeRandom ) * sizeUnits, (size + sizeRandom) * sizeUnits );
		fx.Scale = Animated( particle, "SAll", life, 1 ) ?? Animated( particle, "Sx", life, 1 ) ?? 1f;

		// Quads spin about their normal: a start angle ± random, then RotationAdd ± random degrees per frame.
		float roll = particle.Float( "Rotation", "Z" ), rollRandom = particle.Float( "RotationRandom", "Z" );
		float spin = particle.Float( "RotationAdd", "Z" ), spinRandom = particle.Float( "RotationAddRandom", "Z" );
		if ( roll != 0 || rollRandom != 0 || spin != 0 || spinRandom != 0 )
		{
			fx.ApplyRotation = true;
			fx.InitialRoll = new ParticleFloat( roll - rollRandom, roll + rollRandom );
			Curve Spin( float rate ) => new( new Curve.Frame( 0, 0 ) { Mode = Curve.HandleMode.Linear }, new Curve.Frame( 1, rate * life ) { Mode = Curve.HandleMode.Linear } );
			fx.Roll = new ParticleFloat { Type = ParticleFloat.ValueType.CurveRange, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = Spin( spin - spinRandom ), CurveB = Spin( spin + spinRandom ) };
		}

		// Colour resets to Color x the placement's tint every frame, then ColorR/G/B/A animations scale each channel by value / 255.
		var color = particle.Color( "Color" );
		fx.ApplyColor = true;
		fx.Tint = new Color( color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a );
		var channels = new[] { "ColorR", "ColorG", "ColorB" }.Select( c => Animated( particle, c, life, 1 / 255f ) ).ToArray();
		if ( channels.Any( c => c is not null ) )
		{
			var gradient = new Gradient();
			for ( int i = 0; i <= 16; i++ )
			{
				// Gradients can't vary per particle, so random channels take the middle of their range.
				float Channel( ParticleFloat? c ) => c is not { } f ? 1
					: f.Type == ParticleFloat.ValueType.CurveRange ? (f.CurveA.Evaluate( i / 16f ) + f.CurveB.Evaluate( i / 16f )) / 2 : f.CurveA.Evaluate( i / 16f );
				gradient.AddColor( i / 16f, new Color( Channel( channels[0] ), Channel( channels[1] ), Channel( channels[2] ) ) );
			}
			gradient.AddAlpha( 0, 1 );
			fx.Gradient = new ParticleGradient { Type = ParticleGradient.ValueType.Gradient, Evaluation = ParticleGradient.EvaluationType.Life, GradientA = gradient };
		}
		if ( Animated( particle, "ColorA", life, 1 / 255f ) is { } alpha )
		{
			fx.ApplyAlpha = true;
			fx.Alpha = alpha;
		}

		AddEmitter( go, effect, emitter, particle, units );

		var blend = particle.Text( "BlendMode" ) is { } b && b is not ("Zero" or "UseMaterial") ? b : material.Text( "BlendMode" );
		if ( type == "Locus" )
		{
			// A ribbon through the particle's last LocusHistorySize positions, as wide as the particle.
			float history = Math.Max( 2, particle.Float( "LocusHistorySize", fallback: 10 ) );
			var trail = go.AddComponent<ParticleTrailRenderer>();
			// The texture runs once along the whole ribbon, head to tail, as Glitter stretches it; tiled every few units it
			// broke the Chaos Spear's and the gun pawn's tails into a comb.
			trail.Texturing = TrailTextureConfig.Default with
			{
				Material = Material.Load( $"mount://{host.Ident}/{source.Path}/{materialName}_trail.vmat" ),
				WorldSpace = false,
				Scale = 1,
				TextureAddressMode = Sandbox.Rendering.TextureAddressMode.Clamp,
			};
			trail.MaxPoints = (int)history + 2;
			trail.PointDistance = 1;
			trail.LifeTime = history / 60;
			trail.Width = 4; // full width is Width / 2 x the particle's size, which holds half the quad width
			trail.Color = Color.White;
			trail.Opaque = false;
			trail.BlendMode = blend == "Add" ? BlendMode.Lighten : BlendMode.Normal;
			return;
		}

		var renderer = go.AddComponent<ParticleSpriteRenderer>();
		renderer.Sprite = GameResource.Load<Sprite>( $"mount://{host.Ident}/{source.Path}/{materialName}.sprite" );
		renderer.Additive = blend == "Add"; // ponytail: Subtract and Multiply draw as alpha blends; sprites only have these two
		renderer.Lighting = false;
		renderer.Shadows = false;
		var direction = particle.Text( "DirectionType" );
		renderer.Alignment = direction switch
		{
			"Billboard" or "DirectionalAngle" or "DirectionalAngleBillboard" or null => ParticleSpriteRenderer.BillboardAlignment.LookAtCamera,
			"YRotationOnly" => ParticleSpriteRenderer.BillboardAlignment.RotateToCamera,
			_ => ParticleSpriteRenderer.BillboardAlignment.Object, // EmitterAxis and the fixed axes face the emitter's way
		};
		renderer.FaceVelocity = direction is "DirectionalAngle" or "DirectionalAngleBillboard";

		// The sprite has an animation per pivot and atlas cell, and one cycling every cell at 60 fps.
		int cells = Math.Clamp( (int)(material.Float( "Split", "U", 1 ) * material.Float( "Split", "V", 1 )), 1, 64 );
		var uvType = particle.Text( "UvIndexType" ) ?? "Fixed";
		float interval = particle.Float( "UvChangeInterval" );
		var pivot = particle.Text( "PivotPosition" ) ?? "MiddleCenter";
		// Object-aligned sprites offset their pivot along the object's +Y where billboards use -right, so a quad pinned at
		// its left or right edge would land on the wrong side (the lance pawn's omen pointed back off its lance). Swap them.
		if ( renderer.Alignment == ParticleSpriteRenderer.BillboardAlignment.Object )
			pivot = pivot.Contains( "Left" ) ? pivot.Replace( "Left", "Right" ) : pivot.Replace( "Right", "Left" );
		if ( interval > 0 && cells > 1 && uvType is "RandomOrder" or "SequentialOrder" or "ReverseOrder" or "InitialRandomSequentialOrder" or "InitialRandomReverseOrder" )
		{
			renderer.StartingAnimationName = $"{pivot}*";
			renderer.PlaybackSpeed = 1 / interval;
		}
		else
		{
			// ponytail: per-particle random cells would need one effect per cell; InitialRandom shows its first.
			int cell = uvType.StartsWith( "InitialRandom", StringComparison.Ordinal ) ? (int)particle.Float( "UvIndexStart" ) : (int)particle.Float( "UvIndex" );
			renderer.StartingAnimationName = $"{pivot}{Math.Clamp( cell, 0, cells - 1 )}";
		}
	}

	/// <summary>Where and when the emitter spawns this particle, and how fast it launches.</summary>
	static void AddEmitter( GameObject go, Node effect, Node emitter, Node particle, float units )
	{
		var e = go.AddComponent<GlitterEmitter>();
		e.Shape = emitter.Attributes.GetValueOrDefault( "Type" ) switch
		{
			"Cylinder" => GlitterEmitter.ShapeType.Cylinder,
			"Sphere" => GlitterEmitter.ShapeType.Sphere,
			"Polygon" => GlitterEmitter.ShapeType.Polygon,
			_ => GlitterEmitter.ShapeType.Box,
		};
		var size = ModelLoader.Convert( emitter.Vector( "Size" ) ) * units;
		e.Size = new Vector3( MathF.Abs( size.x ), MathF.Abs( size.y ), MathF.Abs( size.z ) );
		e.Radius = emitter.Float( "Radius" ) * units;
		e.Height = emitter.Float( "Height" ) * units;
		e.StartAngle = emitter.Float( "StartAngle" );
		e.EndAngle = emitter.Float( "EndAngle", fallback: 360 );
		e.Latitude = emitter.Float( "Latitude", fallback: 180 );
		e.Longitude = emitter.Float( "Longitude", fallback: 360 );
		e.PointCount = (int)emitter.Float( "PointCount", fallback: 1 );
		e.Surface = ((int)emitter.Float( "Flags" ) & 2) != 0;
		e.Emission = e.Shape is GlitterEmitter.ShapeType.Sphere or GlitterEmitter.ShapeType.Cylinder
			? emitter.Text( "EmissionDirectionType" ) switch { "Outward" => GlitterEmitter.DirectionMode.Outward, "Inward" => GlitterEmitter.DirectionMode.Inward, _ => GlitterEmitter.DirectionMode.ParticleVelocity }
			: GlitterEmitter.DirectionMode.ParticleVelocity;
		e.Direction = ModelLoader.Convert( particle.Vector( "Direction" ) );
		e.DirectionRandom = ModelLoader.Convert( particle.Vector( "DirectionRandom" ) );
		e.Speed = particle.Float( "Speed" ) * 60 * units; // metres per frame
		e.SpeedRandom = particle.Float( "SpeedRandom" ) * 60 * units;

		// Translation curves slide the particle over its life (charge lines streaming into a muzzle): their overall
		// change per frame, as a steady velocity. ponytail: exact for the linear curves seen; eased ones get their average.
		float Slide( string type )
		{
			var keys = particle.All( "Animation" ).FirstOrDefault( a => a.Attributes.GetValueOrDefault( "Type" ) == type )?.All( "Key" ).ToList();
			if ( keys is not { Count: > 1 } ) return 0;
			float frames = keys[^1].Own( "Time" ) - keys[0].Own( "Time" );
			return frames > 0 ? (keys[^1].Own( "Value" ) - keys[0].Own( "Value" )) / frames * 60 : 0;
		}
		e.Drift = ModelLoader.Convert( new Vector3( Slide( "Tx" ), Slide( "Ty" ), Slide( "Tz" ) ) ) * units;

		// Glitter's own timeline replaces the base emitter's bursts. Placed effects repeat every effect lifetime.
		e.EffectLife = Math.Max( effect.Float( "LifeTime", fallback: 60 ), 1 );
		e.EmitterStart = emitter.Float( "StartTime" );
		e.EmitterLife = emitter.Float( "LifeTime", fallback: 60 );
		e.EmitterLoops = ((int)emitter.Float( "Flags" ) & 1) != 0;
		e.EmissionInterval = emitter.Float( "EmissionInterval" );
		e.ParticlesPerEmission = emitter.Float( "ParticlePerEmission", fallback: 1 );
		e.Burst = 0;
		e.Rate = 0;
		e.Loop = true;
	}

	/// <summary>
	/// An Animation of <paramref name="type"/> as a curve over the particle's life, values times <paramref name="scale"/>.
	/// The earlier key's interpolation shapes each segment; Hermite slopes are per frame. Keys with a random range
	/// become a curve pair the particle picks between.
	/// </summary>
	static ParticleFloat? Animated( Node owner, string type, float life, float scale )
	{
		var animation = owner.All( "Animation" ).FirstOrDefault( a => a.Attributes.GetValueOrDefault( "Type" ) == type );
		var keys = animation?.All( "Key" ).ToList();
		if ( keys is not { Count: > 0 } ) return null;

		// RandomFlags: bits 0-1 enable it, bit 0 takes the curve's range over the key's, bit 2 makes it ±, bit 5
		// multiplies (CAnimationCurve's key evaluation, 0x6bfb10).
		int flags = (int)animation.Float( "RandomFlags" );
		bool random = (flags & 3) != 0;
		Curve Build( float pick )
		{
			return new Curve( keys.Select( key =>
			{
				float range = (flags & 1) != 0 ? animation.Float( "RandomRange" ) : key.Float( "RandomRange" );
				float r = random ? ((flags & 4) != 0 ? -range : 0) + ((flags & 4) != 0 ? 2 * range : range) * pick : 0;
				float value = key.Own( "Value" );
				value = (flags & 0x20) != 0 ? value * (1 + r) : value + r;
				return new Curve.Frame( key.Own( "Time" ) / life, value * scale, -key.Float( "InParam" ) * life * scale, key.Float( "OutParam" ) * life * scale )
				{
					Mode = key.Text( "InterpolationType" ) switch
					{
						"Constant" => Curve.HandleMode.Stepped,
						"Hermite" => Curve.HandleMode.Split,
						_ => Curve.HandleMode.Linear,
					},
				};
			} ) );
		}

		return random
			? new ParticleFloat { Type = ParticleFloat.ValueType.CurveRange, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = Build( 0 ), CurveB = Build( 1 ) }
			: new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = Build( 0 ) };
	}

	static Vector3 Position( Vector3 hedgehog, float scale ) => ModelLoader.Convert( hedgehog ) * ModelLoader.Scale * scale;

	/// <summary>Glitter's Euler angles in degrees, applied X then Y then Z about Hedgehog's axes.</summary>
	static Rotation Euler( Vector3 degrees )
	{
		var q = System.Numerics.Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitZ, degrees.z.DegreeToRadian() )
			* System.Numerics.Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitY, degrees.y.DegreeToRadian() )
			* System.Numerics.Quaternion.CreateFromAxisAngle( System.Numerics.Vector3.UnitX, degrees.x.DegreeToRadian() );
		return new Rotation( q.Z, q.X, q.Y, q.W );
	}
}

/// <summary>
/// A .gtm particle material as a sprite. Its Split U x V atlas is cut into cells, and every pivot gets an animation per
/// cell ("MiddleCenter3") plus one stepping through all of them at 60 fps ("MiddleCenter*"); renderers pick theirs by name.
/// </summary>
public class GlitterSpriteLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	protected override object Load()
	{
		var material = Glitter.Read( archive.Read( file ) );
		var texture = Host.LoadTexture( archive, material.Text( "Texture" ) ?? "" ) ?? Texture.White;
		int u = Math.Max( 1, (int)material.Float( "Split", "U", 1 ) ), v = Math.Max( 1, (int)material.Float( "Split", "V", 1 ) );

		var cells = new List<Texture>();
		if ( u * v == 1 )
			cells.Add( texture );
		else
		{
			int w = Math.Max( 1, texture.Width / u ), h = Math.Max( 1, texture.Height / v );
			for ( int i = 0; i < Math.Min( u * v, 64 ); i++ )
			{
				var pixels = new byte[w * h * 4];
				texture.GetPixels( (i % u * w, i / u * h, w, h), 0, 0, pixels.AsSpan(), ImageFormat.RGBA8888 );
				cells.Add( Texture.Create( w, h ).WithData( pixels ).WithMips().Finish() );
			}
		}

		var sprite = new Sprite { Animations = new() };
		foreach ( var (pivot, origin) in Glitter.Pivots )
		{
			for ( int i = 0; i < cells.Count; i++ )
				sprite.Animations.Add( new Sprite.Animation { Name = $"{pivot}{i}", Origin = origin, Frames = [new Sprite.Frame { Texture = cells[i] }] } );
			sprite.Animations.Add( new Sprite.Animation { Name = $"{pivot}*", Origin = origin, FrameRate = 60, Frames = cells.Select( c => new Sprite.Frame { Texture = c } ).ToList() } );
		}
		return sprite;
	}
}

/// <summary>A .gtm particle material as a trail material for Locus particles: the default line material with its texture.</summary>
public class GlitterTrailLoader( Archive archive, string file ) : ResourceLoader<GenerationsMount>
{
	protected override object Load()
	{
		var trail = Material.Load( "materials/default/default_line.vmat" ).CreateCopy( Path );
		if ( Host.LoadTexture( archive, Glitter.Read( archive.Read( file ) ).Text( "Texture" ) ?? "" ) is { } texture )
			trail.Set( "g_tColor", texture );
		return trail;
	}
}
