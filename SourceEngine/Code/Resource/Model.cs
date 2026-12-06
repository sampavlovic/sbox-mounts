using System;

namespace Source1;

internal sealed class ModelLoader( string fullPath, bool mirrored = false ) : ResourceLoader<SourceGameMount>
{
	internal const string MirroredView = "mirrored.vmdl";
	private volatile Task<SourceModel> _prepared;
	private volatile WeakReference<Model> _built;

	protected override object Load()
	{
		// A synchronous caller can wait for an existing worker read without pumping the main thread.
		var pending = _prepared;
		var source = pending is null ? Host.ReadSourceModel( fullPath, animated: true ) : pending.GetAwaiter().GetResult();
		if ( pending is not null && ReferenceEquals( _prepared, pending ) )
			_prepared = null;
		var model = source.Build( Path, mirrored );
		if ( model.IsValid() && !model.IsError )
			_built = new( model );

		return model;
	}

	/// <summary>
	/// <see cref="Model.LoadAsync(string)"/>, but a mounted Source model's files are read on a worker thread first: the
	/// engine's own load reads them on the main thread, seconds for a model with thousands of animations.
	/// </summary>
	internal static Task<Model> LoadAsync( string path )
	{
		const string scheme = "mount://";
		if ( path?.StartsWith( scheme, StringComparison.OrdinalIgnoreCase ) == true && path.IndexOf( '/', scheme.Length ) is var end and > 0
			&& Sandbox.Mounting.Directory.Get( path[scheme.Length..end] )?.GetByPath( path ) is ModelLoader loader )
			return loader.LoadPreparedAsync();
		return Model.LoadAsync( path );
	}

	/// <summary>Starts reading a model's files on a worker thread, for a later <see cref="Model.Load(string)"/> to wait for.</summary>
	internal static void Prepare( string path )
	{
		const string scheme = "mount://";
		if ( path.IndexOf( '/', scheme.Length ) is var end and > 0
			&& Sandbox.Mounting.Directory.Get( path[scheme.Length..end] )?.GetByPath( path ) is ModelLoader loader
			&& loader._built?.TryGetTarget( out _ ) != true )
			loader.StartRead();
	}

	private void StartRead() => _prepared ??= Host.PrepareSourceModel( fullPath );

	internal async Task<Model> LoadPreparedAsync()
	{
		await GameTask.MainThread();
		var mount = Host;
		if ( !mount.IsMounted || !ReferenceEquals( mount.GetByPath( Path ), this ) )
			return null;

		if ( _built?.TryGetTarget( out var cached ) == true && cached.IsValid() && !cached.IsError )
			return await Model.LoadAsync( Path );

		var pending = _prepared ??= mount.PrepareSourceModel( fullPath );
		try
		{
			await pending;
			if ( !mount.IsMounted || !ReferenceEquals( mount.GetByPath( Path ), this ) )
				return null;

			return await Model.LoadAsync( Path );
		}
		finally
		{
			if ( ReferenceEquals( _prepared, pending ) )
				_prepared = null;
		}
	}

	// A model's skeleton and clips are only known once its animations are read, so they aren't listed while mounting.
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = default;
		if ( !mirrored && name == MirroredView )
		{
			type = ResourceType.Model;
			return new ModelLoader( fullPath, true );
		}

		if ( name.Equals( SourceAnimations.SkeletonName, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.AnimationSkeleton;
			return new SkeletonLoader();
		}

		if ( name.Equals( PickupPoseLoader.FileName, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.AnimationGraph;
			return new PickupPoseLoader();
		}

		if ( !name.EndsWith( ".anim", StringComparison.OrdinalIgnoreCase ) )
			return null;

		type = ResourceType.AnimationClip;
		return new ClipLoader( name[..^5] );
	}
}

internal sealed partial class SourceModelBuilder( SourceGameMount mount, string fullPath, bool mirrored = false )
{
	private SourceGameMount Host { get; } = mount;
	private string FullPath { get; } = fullPath;
	private string ContentRoot { get; } = SourceGameMount.GetContentRoot( fullPath, "models" );
	internal Model BuildModel( MdlFile mdl, VtxFile vtx, PhyFile physics, string name = null, Transform[] referencePose = null,
		StaticPropLighting lighting = null, MdlFile.ImportedAnimations animations = null )
	{
		var builder = Model.Builder.WithName( name );
		var flexNames = mdl.FlexNames.ToArray();
		var bodyGroupNames = AddBodyGroups( builder, mdl );
		var materials = new MaterialSlots( this, mdl, vtx, lighting );
		var boneTransforms = GetBoneTransforms( mdl, referencePose );
		VertexTransform[] skinTransforms = null;
		if ( referencePose is not null )
		{
			skinTransforms = new VertexTransform[boneTransforms.Length];
			for ( var i = 0; i < skinTransforms.Length; i++ )
			{
				var matrix = mdl.Bones[i].PoseToBone;
				var bone = boneTransforms[i];
				skinTransforms[i] = new VertexTransform(
					bone.Rotation * new Vector3( matrix.M11, matrix.M21, matrix.M31 ),
					bone.Rotation * new Vector3( matrix.M12, matrix.M22, matrix.M32 ),
					bone.Rotation * new Vector3( matrix.M13, matrix.M23, matrix.M33 ),
					bone.PointToWorld( new Vector3( matrix.M14, matrix.M24, matrix.M34 ) ) );
			}
		}
		var viewBounds = GetViewBounds( mdl, vtx, skinTransforms );
		var boneBounds = AddGeometry( builder, mdl, vtx, materials, viewBounds, bodyGroupNames, flexNames, skinTransforms, lighting,
			retainBoneSurfaces: animations is not null );
		materials.AddGroups( builder );

		var boneNames = AddSkeleton( builder, mdl, boneBounds, boneTransforms, parentLocal: vtx == null );
		foreach ( var rule in mdl.QuaternionBones )
			builder.AddPoseConstraint( boneNames[rule.Driver], boneNames[rule.Target], rule.Samples );

		PhysicsPlan physicsPlan = null;
		if ( physics != null )
		{
			try
			{
				physicsPlan = PreparePhysics( physics, mdl, boneTransforms, boneNames, rebound: mdl.IsRespawn && referencePose is not null );
			}
			catch ( InvalidDataException e )
			{
				Log.Trace( $"{FullPath}: physics was not imported: {e.Message}" );
			}
			if ( physicsPlan != null )
				AddPhysics( builder, physics, physicsPlan );
		}

		AddMetadata( builder, mdl, boneNames, viewBounds );
		AddHitboxes( builder, mdl, boneNames );
		AddGameData( builder, mdl, physics );
		if ( mdl.FlexRules is { } rules && Host.ExpressionFile( "phonemes" ) is { } phonemes )
		{
			var frames = SpeechMorphFrames.Build( rules, phonemes );
			if ( frames.Count > 0 ) builder.WithData( frames );
		}

		string[] animatedBones = null;
		if ( animations is not null )
		{
			var sequences = animations.StoredSequences();
			Host.ConfigureSequenceEvents( sequences );
			builder.WithData( sequences );
			if ( mdl.JiggleBones.Length > 0 ) builder.WithData( mdl.JiggleBones );
			builder.WithData( animations.Clips.Where( animation => animation.PoseLayer is not null ).Select( animation => animation.PoseLayer ).Distinct().ToArray() );
			builder.WithData( animations.PoseParameters );
			// IK target bones ride on the bone their rule is relative to; the clips animate them.
			animatedBones = [.. boneNames, .. animations.IkBones.Select( x => x.Name )];
			foreach ( var (target, parent) in animations.IkBones )
			{
				if ( parent < 0 ) continue;
				// Bones are given in model space when the model has meshes, as the skeleton's own are.
				var bind = vtx == null ? new Transform( Vector3.Zero ) : boneTransforms[parent];
				builder.AddBone( target, bind.Position, bind.Rotation, boneNames[parent] );
			}
			if ( name is not null )
			{
				builder.WithData( new SourceModelAnimationData
				{
					Skeleton = SourceAnimations.SkeletonPath( name ),
					ClipFolder = SourceAnimations.ClipFolder( name ),
					GroundBones = animations.GroundBones,
					Clips = animations.Clips.Select( animation => animation.Name ).Distinct( StringComparer.OrdinalIgnoreCase ).ToArray()
				} );
			}
		}

		builder.WithViewBounds( viewBounds );
		var result = builder.Create();
		if ( animations is not null && name is not null )
		{
			// The skeleton and clips are mounted resources of their own, created when something first loads them.
			Host.AddAnimations( name, new SourceAnimations( animatedBones.Select( ( bone, index ) =>
			{
				if ( index >= boneNames.Length && animations.IkBones[index - boneNames.Length].Parent < 0 )
					return (bone, SourceAnimations.ModelSpace, Transform.Zero);
				var built = result.Bones.GetBone( bone );
				if ( built is null ) return (bone, (string)null, Transform.Zero);
				return (bone, built.Parent?.Name, built.Parent is null ? built.LocalTransform : built.Parent.LocalTransform.ToLocal( built.LocalTransform ));
			} ).ToArray(), animations.BoneMasks, animations.Clips, animations.IkEndBones, animations.GroundBones, animations.BakeStack ) );
		}
		if ( physicsPlan != null )
			ValidatePhysics( result, physics, physicsPlan );
		return result;
	}
}
