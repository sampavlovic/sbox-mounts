namespace FoxEngine;

/// <summary>
/// One model drawn, and collided with, at many places. Fox levels stand tens of thousands of props; this keeps them out
/// of the scene tree, one GameObject per model instead of one per placement. The collision is the model's own, the game's
/// character collision from its .geom, as one static body with a shape per placement.
/// </summary>
[Title( "Fox Model Instances" )]
[Icon( "grid_view" )]
public sealed class FoxModelInstances : Collider
{
	[Property] public Model Model { get; set; }

	/// <summary>Where the model stands, relative to this object.</summary>
	[Property, Hide] public List<Transform> Instances { get; set; } = new();

	readonly List<SceneObject> objects = new();

	// Triangle meshes, which can only be static
	public override bool IsConcave => true;

	// Built once on enable. Changing Model/Instances or moving the object needs a disable/enable to show
	protected override void OnEnabled()
	{
		if ( Model is null || Model.MeshCount == 0 )
			return;

		foreach ( var instance in Instances )
		{
			var so = new SceneObject( Scene.SceneWorld, Model, WorldTransform.ToWorld( instance ) );
			so.SetComponentSource( this ); // clicking an instance in the editor selects this object
			objects.Add( so );
		}
	}

	protected override void OnDisabled()
	{
		foreach ( var so in objects )
			so.Delete();

		objects.Clear();
	}

	protected override IEnumerable<PhysicsShape> CreatePhysicsShapes( PhysicsBody targetBody, Transform local )
	{
		if ( Model?.Physics is not { } physics )
			yield break;

		foreach ( var instance in Instances )
		{
			var placement = local.ToWorld( instance );
			foreach ( var part in physics.Parts )
			{
				foreach ( var mesh in part.Meshes )
					yield return targetBody.AddShape( mesh, placement.ToWorld( part.Transform ), false, false );
			}
		}
	}
}
