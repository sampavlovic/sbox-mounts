namespace HedgehogEngine;

/// <summary>
/// What a Generations character's materials need from the scene every frame: where its head is (the eyes'
/// painted highlight hangs off it), the current motion's eye UV offsets (the game aims the irises per motion
/// with .uv-anim tracks) and the rim light its skin falloff glows with.
/// </summary>
[Title( "Hedgehog Character" ), Category( "Sonic Generations" ), Icon( "face" )]
public sealed class HedgehogCharacter : Component, Component.ExecuteInEditor
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>Lights the skin's falloff rim. Brighter for a stronger fresnel glow.</summary>
	[Property] public Color RimLight { get; set; } = new( 0.35f, 0.38f, 0.45f );

	protected override void OnPreRender()
	{
		var renderer = Renderer;
		if ( !renderer.IsValid() || renderer.Model is null ) return;
		var attributes = renderer.Attributes;

		if ( renderer.TryGetBoneTransform( "Head", out var head ) )
		{
			attributes.Set( "HedgehogHeadPosition", head.Position );
			// The head bone's axes in s&box space: Hedgehog x/y/z (after the same axis swap as its vertices) are its forward/left/up.
			attributes.Set( "HedgehogHeadAxisX", head.Rotation.Forward * head.Scale.x );
			attributes.Set( "HedgehogHeadAxisY", head.Rotation.Left * head.Scale.y );
			attributes.Set( "HedgehogHeadAxisZ", head.Rotation.Up * head.Scale.z );
			attributes.Set( "HedgehogHasHead", 1f );
		}

		var (left, right) = EyeAnimations.Find( renderer.Model, renderer.UseAnimGraph ? null : renderer.Sequence.Name );
		float time = renderer.UseAnimGraph ? 0 : renderer.Sequence.Time;
		var l = left?.Sample( time ) ?? default;
		var r = right?.Sample( time ) ?? default;
		attributes.Set( "HedgehogEyeOffset", new Vector4( l.x, l.y, r.x, r.y ) );
		attributes.Set( "HedgehogRimLight", new Vector3( RimLight.r, RimLight.g, RimLight.b ) );
	}
}
