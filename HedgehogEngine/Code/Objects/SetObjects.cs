using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HedgehogEngine;

/// <summary>
/// A stage's set objects (springs, rings, enemies...), placed from its .set.xml the way the game places them: each is
/// the spawn menu's prefab, at the placement's position and rotation, set up with that placement's own values. A
/// placement repeated down a line (MultiSetParam: a row of rings) is placed at each of its points.
/// </summary>
static class SetObjects
{
	/// <summary>What a set type becomes: a prefab under entities/, and how a placement's values set it up.</summary>
	readonly record struct Kind( string Prefab, Action<GameObject, Values> Setup = null, bool Character = false );

	// The set types there are prefabs for. Enemies keep their prefab's values: theirs are tuned for roaming free, where
	// the set data's are for the game's lanes and paths.
	static Kind? For( string type, Values v ) => type switch
	{
		"Spring" => new( "objects/spring", Spring ),
		"WideSpring" => new( "objects/widespring", Spring ),
		"SpringClassic" => new( "objects/classicspring", Spring ),
		"SpringClassicYellow" => new( "objects/classicspringyellow", Spring ),
		"DashPanel" => new( "objects/dashpanel", DashPanel ),
		"ClassicDashPanel" => new( "objects/classicdashpanel", DashPanel ),
		"DashRing" => new( "objects/dashring", DashRing ),
		"RainbowRing" => new( "objects/rainbowring", DashRing ),
		// The exe's tables: JumpBoard's angle types are the small 15° and 30° boards, JumpBoard3D's sizes the 30° M and L.
		"JumpBoard" => new( v.Number( "AngleType" ) == 0 ? "objects/jumppanel15" : "objects/jumppanelsmall", JumpPanel ),
		"JumpBoard3D" => new( v.Number( "SizeType" ) == 0 ? "objects/jumppanel" : "objects/jumppanellarge", JumpPanel ),
		"ClassicJumpBoard" => new( "objects/classicjumppanel", ( go, v ) => { JumpPanel( go, v ); go.Components.Get<JumpPanel>().Angle = v.Number( "ClassicJumpAngleOnNormal", 44 ); } ),
		"Ring" => new( "objects/ring", ( go, v ) => go.Components.Get<Ring>().ResetTime = v.Flag( "IsReset" ) ? v.Number( "ResetTime" ) : 0 ),
		"SuperRing" => new( "objects/superring" ),
		// The exe's balloon models and pops run blue, green, red, yellow.
		"Balloon" => new( $"objects/balloon{(int)v.Number( "BalloonColor" ) switch { 1 => "green", 2 => "red", 3 => "yellow", _ => "blue" }}", Balloon ),
		"ClassicItemBox" => new( "objects/itembox", ItemBox ),
		"EnemyMotora2D" or "EnemyMotora3D" => new( "npcs/motobug", Character: true ),
		"EnemySpinner" or "EnemySpinner2D" => new( "npcs/spinner", Character: true ),
		"EnemyGunHunter2D" or "EnemyGunHunter3D" => new( "npcs/gunhunter", Character: true ),
		"EnemyGanigani2D" or "EnemyGanigani3D" => new( "npcs/crabmeat", Character: true ),
		"EnemyGunBeetle2D" or "EnemyGunBeetle3D" => new( "npcs/gunbeetle", Character: true ),
		"EnemyLander2D" or "EnemyLander3D" => new( "npcs/lander", Character: true ),
		"EnemyAeroCannon" => new( "npcs/aerocannon", Character: true ),
		"EnemyPawn2D" or "EnemyPawn3D" => new( "npcs/eggpawn", Pawn( EggPawn.Kinds.Punch ), true ),
		"EnemyPawnPla2D" or "EnemyPawnPla3D" => new( "npcs/eggpawn", Pawn( EggPawn.Kinds.Pickaxe ), true ),
		"EnemyPawnGun2D" or "EnemyPawnGun3D" => new( "npcs/eggpawn", Pawn( EggPawn.Kinds.Gun ), true ),
		"EnemyPawnLance2D" or "EnemyPawnLance3D" => new( "npcs/eggpawn", Pawn( EggPawn.Kinds.Lance ), true ),
		_ => null,
	};

	static void Spring( GameObject go, Values v ) => go.Components.Get<Spring>().With( s =>
	{
		s.FirstSpeed = v.Number( "FirstSpeed", s.FirstSpeed );
		s.KeepVelocityDistance = v.Number( "KeepVelocityDistance", s.KeepVelocityDistance );
		s.OutOfControl = v.Number( "OutOfControl", s.OutOfControl );
	} );

	static void DashPanel( GameObject go, Values v ) => go.Components.Get<DashPanel>().With( d =>
	{
		d.ConstantSpeed = v.Flag( "IsConstantStartVelocity" );
		d.Speed = v.Number( "Speed", d.Speed );
		d.SpeedMin = v.Number( "SpeedMin", d.SpeedMin );
		d.SpeedMax = v.Number( "SpeedMax", d.SpeedMax );
		d.OutOfControl = v.Number( "OutOfControl", d.OutOfControl );
	} );

	static void DashRing( GameObject go, Values v ) => go.Components.Get<DashRing>().With( d =>
	{
		d.FirstSpeed = v.Number( "FirstSpeed", d.FirstSpeed );
		d.KeepVelocityDistance = v.Number( "KeepVelocityDistance", d.KeepVelocityDistance );
		d.OutOfControl = v.Number( "OutOfControl", d.OutOfControl );
	} );

	static void JumpPanel( GameObject go, Values v ) => go.Components.Get<JumpPanel>().With( j =>
	{
		j.ImpulseSpeed = v.Number( "ImpulseSpeedOnNormal", j.ImpulseSpeed );
		j.OutOfControl = v.Number( "OutOfControl", j.OutOfControl );
	} );

	static void Balloon( GameObject go, Values v ) => go.Components.Get<Balloon>().With( b =>
	{
		b.UpSpeed = v.Number( "UpSpeed", b.UpSpeed );
		b.SpeedMin = v.Number( "SpeedMin", b.SpeedMin );
		b.SpeedMax = v.Number( "SpeedMax", b.SpeedMax );
		b.ReviveTime = v.Number( "ReviveTime", 5 );
	} );

	static void ItemBox( GameObject go, Values v ) => go.Components.Get<ItemBox>().With( b =>
	{
		b.LaunchSpeed = v.Number( "LaunchSpeed", b.LaunchSpeed );
		b.Gravity = v.Number( "Gravity", b.Gravity );
		b.Item = HedgehogEngine.ItemBox.FromSetType( (int)v.Number( "ItemType" ) );
	} );

	static Action<GameObject, Values> Pawn( EggPawn.Kinds kind ) => ( go, _ ) => go.Components.Get<EggPawn>().Kind = kind;

	/// <summary>A placement's own values (its leaf elements), read by name.</summary>
	sealed class Values( string xml )
	{
		readonly Dictionary<string, string> values = Regex.Matches( xml, @"<(\w+)>\s*([^<]*?)\s*</\1>" )
			.GroupBy( m => m.Groups[1].Value ).ToDictionary( g => g.Key, g => g.First().Groups[2].Value );

		public float Number( string name, float fallback = 0 ) =>
			values.TryGetValue( name, out var text ) && float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;
		public bool Flag( string name ) => values.TryGetValue( name, out var text ) && text == "true";
	}

	/// <summary>Places the set objects of one .set.xml in the scene being built. Returns how many.</summary>
	public static int Place( GenerationsMount host, string setXml )
	{
		var text = Regex.Replace( setXml, "<!--.*?-->", "", RegexOptions.Singleline );
		var body = Regex.Match( text, "<SetObject>(.*)</SetObject>", RegexOptions.Singleline ).Groups[1].Value;
		// A layer its designers hid (LayerDefine's IsVisible) stays out.
		var layer = Regex.Match( body, "<LayerDefine>(.*?)</LayerDefine>", RegexOptions.Singleline ).Groups[1].Value;
		if ( Regex.IsMatch( layer, @"<IsVisible>\s*false\s*</IsVisible>" ) ) return 0;

		int placed = 0;
		var prefabs = new Dictionary<string, PrefabFile>();
		foreach ( Match match in Regex.Matches( body, @"<(\w+)>(.*?)</\1>", RegexOptions.Singleline ) )
		{
			var block = match.Groups[2].Value;
			var multi = Regex.Match( block, "<MultiSetParam>(.*?)</MultiSetParam>", RegexOptions.Singleline );
			var own = multi.Success ? block.Remove( multi.Index, multi.Length ) : block;
			var values = new Values( own );
			if ( For( match.Groups[1].Value, values ) is not { } kind ) continue;

			var path = $"mount://{host.Ident}/entities/{kind.Prefab}.prefab";
			if ( !prefabs.TryGetValue( path, out var prefab ) )
				prefabs[path] = prefab = PrefabFile.Load( path ); // null when this install lacks the model
			if ( prefab is null ) continue;

			// Its own point, then the line's: every Element is another placement.
			var points = new List<(Vector3, Rotation)> { Point( own ) };
			if ( multi.Success )
				foreach ( Match element in Regex.Matches( multi.Groups[1].Value, "<Element>(.*?)</Element>", RegexOptions.Singleline ) )
					points.Add( Point( element.Groups[1].Value ) );

			foreach ( var (position, rotation) in points )
			{
				var go = GameObject.Clone( prefab, new CloneConfig( new Transform( position ) ) );
				if ( go is null ) continue;
				if ( kind.Character )
				{
					go.WorldRotation = Rotation.FromYaw( rotation.Angles().yaw ); // characters stand upright, facing its way
				}
				else
				{
					// The model sits exactly as the game sets it; the prefab's turn for the spawn menu comes off.
					var holder = go.Children.FirstOrDefault( c => c.Name == "Model" );
					go.WorldRotation = rotation * (holder?.LocalRotation.Inverse ?? Rotation.Identity);
				}
				kind.Setup?.Invoke( go, values );
				placed++;
			}
		}
		return placed;
	}

	// { <Position><x/><y/><z/></Position>, <Rotation><w/><x/><y/><z/></Rotation> } in Hedgehog space, to s&box.
	static (Vector3, Rotation) Point( string xml )
	{
		string Group( string name ) => Regex.Match( xml, $@"<{name}>(.*?)</{name}>", RegexOptions.Singleline ).Groups[1].Value;
		float F( string group, string name, float fallback = 0 ) =>
			Regex.Match( group, $@"<{name}>\s*([^<]*?)\s*</{name}>" ) is { Success: true } m
			&& float.TryParse( m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : fallback;
		var p = Group( "Position" );
		var r = Group( "Rotation" );
		return (ModelLoader.Convert( new Vector3( F( p, "x" ), F( p, "y" ), F( p, "z" ) ) ) * ModelLoader.Scale,
			new Rotation( F( r, "z" ), F( r, "x" ), F( r, "y" ), F( r, "w", 1 ) ));
	}
}
