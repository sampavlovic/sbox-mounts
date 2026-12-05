namespace Source1;

/// <summary>
/// Configures isolated 3D skybox render attributes: clamps miniature vista cards inside the near plane
/// and applies sky_camera or scaled world Respawn height fog inside the 3D skybox scene.
/// </summary>
[Hide]
public sealed class RespawnSkyboxProjection : Component, Component.ExecuteInEditor, Component.DontExecuteOnServer
{
	private const float SkyProjectionNear = 0.001f;

	[Property, Hide] public Vector4 FogDensity { get; set; }
	[Property, Hide] public Vector4 FogColor { get; set; }
	[Property, Hide] public Vector4 FogDirectionalColor { get; set; }
	[Property, Hide] public Vector4 FogDirection { get; set; }
	[Property, Hide] public Vector4 FogHeight { get; set; }

	internal void ConfigureFog( RespawnFogParameters fog )
	{
		FogDensity = fog.Density;
		FogColor = fog.Color;
		FogDirectionalColor = fog.DirectionalColor;
		FogDirection = fog.Direction;
		FogHeight = fog.Height;
	}

	protected override void OnEnabled() => Apply();

	protected override void OnUpdate() => Apply();

	protected override void OnPreRender() => Apply();

	protected override void OnDisabled()
	{
		if ( !Scene.IsValid() )
			return;
		ApplyToScene( 0f, default );
	}

	private void Apply()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || !Scene.IsValid() )
			return;
		var fog = new RespawnFogParameters( FogDensity, FogColor, FogDirectionalColor, FogDirection, FogHeight );
		ApplyToScene( SkyProjectionNear, fog );
	}

	private void ApplyToScene( float projectionNear, RespawnFogParameters fog )
	{
		// SceneSkybox3D renders this SceneWorld from the main camera without binding this Scene's RenderAttributes,
		// so push skybox projection and fog onto every skybox ModelRenderer's SceneObject attributes directly.
		Scene.RenderAttributes.Set( "R2SkyProjectionNear", projectionNear );
		fog.Apply( Scene.RenderAttributes );
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			if ( !renderer.IsValid() || !renderer.SceneObject.IsValid() )
				continue;
			renderer.SceneObject.Attributes.Set( "R2SkyProjectionNear", projectionNear );
			fog.Apply( renderer.SceneObject.Attributes );
		}
	}
}
