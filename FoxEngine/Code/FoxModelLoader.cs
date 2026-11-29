using FoxEngine.Formats;

namespace FoxEngine;

/// <summary>
/// A .fmdl as a model, with the character collision of the .geom beside it. Either can be missing: a .geom placed
/// without a model is invisible collision.
/// </summary>
internal sealed class FoxModelLoader( FoxGameMount mount, (QarEntryRef Package, FpkFile.Entry File)? fmdl, (QarEntryRef Package, FpkFile.Entry File)? geom ) : ResourceLoader<FoxGameMount>
{
	static readonly Material DefaultMaterial = Material.Load( "materials/dev/primary_white.vmat" );

	// Used when a mesh has no normal/SRM map: flat normal (A/G = 0.5), roughness 0.8, not metallic
	static readonly Texture FlatNormal = Texture.Create( 1, 1 ).WithData( new byte[] { 128, 128, 128, 128 } ).Finish();
	static readonly Texture DefaultSrm = Texture.Create( 1, 1 ).WithData( new byte[] { 128, 204, 0, 255 } ).Finish();

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );

		if ( fmdl is { } model )
			AddMeshes( builder, FmdlFile.Read( mount.ReadPackaged( model.Package, model.File ) ) );

		// The game's character collision, a triangle soup in the model's space. Its polygons wind counter-clockwise seen
		// from outside, as s&box wants (unlike Fox's render meshes), and the axis swap is a rotation, so the winding stays
		if ( geom is { } g )
		{
			try
			{
				var (points, indices) = GeomFile.ReadCharacterCollision( mount.ReadPackaged( g.Package, g.File ) );
				if ( indices.Count > 0 )
					builder.AddCollisionMesh( points.Select( FoxSpace.Position ).ToList(), indices );
			}
			catch ( System.Exception e )
			{
				Log.Warning( $"No collision for {Path}: {e.Message}" );
			}
		}

		return builder.Create();
	}

	void AddMeshes( ModelBuilder builder, FmdlFile fmdl )
	{
		// Every texture LoadMaterial is about to ask for, read in parallel. Creating them stays on this thread
		var ahead = mount.ReadTexturesAhead( fmdl.Meshes.Where( m => Drawn( m ) && mount.GetTexturePath( m.BaseTexture ) is not null )
			.SelectMany( m => new[] { m.BaseTexture, m.NormalTexture, m.SrmTexture } ) );

		for ( int meshIndex = 0; meshIndex < fmdl.Meshes.Count; meshIndex++ )
		{
			var m = fmdl.Meshes[meshIndex];
			if ( !Drawn( m ) )
				continue;

			// Fox front faces are clockwise: convert axes and flip winding
			var vertices = new Vertex[m.Positions.Length];
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var t = m.Tangents[i];
				vertices[i] = new Vertex
				{
					position = FoxSpace.Position( m.Positions[i] ),
					normal = FoxSpace.Direction( m.Normals[i] ),
					tangent = new Vector4( FoxSpace.Direction( new( t.X, t.Y, t.Z ) ), t.W ),
					texcoord = new Vector2( m.TexCoords[i].X, m.TexCoords[i].Y )
				};
			}

			var indices = m.Indices;
			for ( int i = 0; i + 2 < indices.Length; i += 3 )
				(indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);

			var mesh = new Mesh( LoadMaterial( m, meshIndex ) ) { Bounds = BBox.FromPoints( vertices.Select( v => v.position ) ) };
			mesh.CreateVertexBuffer( vertices.Length, vertices );
			mesh.CreateIndexBuffer( indices.Length, indices );
			builder.AddMesh( mesh );
		}

		foreach ( var texture in ahead )
			texture.Discard();
	}

	// Shadow-only proxies (low poly hulls with a mask texture) are dropped, the visible meshes cast the shadows instead
	static bool Drawn( FmdlMesh m ) => m.Positions.Length > 0 && m.Indices.Length > 0 && (m.ShadowFlags & 2) == 0;

	Material LoadMaterial( FmdlMesh m, int meshIndex )
	{
		var basePath = mount.GetTexturePath( m.BaseTexture );
		if ( basePath is null )
			return DefaultMaterial;

		// Material names must end in .vmat or creation fails
		var material = Material.Create( $"{Path}_{meshIndex}.vmat", "shaders/fox_model" );
		if ( material is null )
			return DefaultMaterial;

		material.Set( "g_tColor", Texture.Load( basePath ) );
		material.Set( "g_tNormal", LoadTexture( m.NormalTexture ) ?? FlatNormal );
		material.Set( "g_tSrm", LoadTexture( m.SrmTexture ) ?? DefaultSrm );
		material.SetFeature( "F_ALPHA_TEST", (m.AlphaFlags & 0xC0) != 0 ? 1 : 0 );
		return material;
	}

	Texture LoadTexture( ulong hash ) => mount.GetTexturePath( hash ) is { } path ? Texture.Load( path ) : null;

	struct Vertex
	{
		[VertexLayout.Position] public Vector3 position;
		[VertexLayout.Normal] public Vector3 normal;
		[VertexLayout.Tangent] public Vector4 tangent;
		[VertexLayout.TexCoord] public Vector2 texcoord;
	}
}
