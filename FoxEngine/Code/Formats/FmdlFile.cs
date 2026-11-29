using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using V2 = System.Numerics.Vector2;
using V3 = System.Numerics.Vector3;
using V4 = System.Numerics.Vector4;

namespace FoxEngine.Formats;

/// <summary>
/// Phantom Pain FMDL (v2.04). Reads LOD0 geometry and material texture references, no skinning.
/// </summary>
internal sealed class FmdlFile
{
	public List<FmdlMesh> Meshes { get; } = new();

	static readonly ulong BaseTexSrgb = FoxHashing.StrCode64( "Base_Tex_SRGB" );
	static readonly ulong BaseTexLin = FoxHashing.StrCode64( "Base_Tex_LIN" );
	static readonly ulong NormalTex = FoxHashing.StrCode64( "NormalMap_Tex_NRM" );
	static readonly ulong SrmTex = FoxHashing.StrCode64( "SpecularMap_Tex_LIN" );

	public static FmdlFile Read( byte[] data )
	{
		var d = data.AsSpan();
		if ( BinaryPrimitives.ReadUInt32LittleEndian( d ) != 0x4C444D46 ) // "FMDL"
			throw new InvalidDataException( "Not an FMDL file" );

		int infoOffset = (int)BinaryPrimitives.ReadUInt64LittleEndian( d[8..] );
		int s0Count = BinaryPrimitives.ReadInt32LittleEndian( d[0x20..] );
		int s1Count = BinaryPrimitives.ReadInt32LittleEndian( d[0x24..] );
		int s0Offset = BinaryPrimitives.ReadInt32LittleEndian( d[0x28..] );
		int s1Offset = BinaryPrimitives.ReadInt32LittleEndian( d[0x30..] );

		// Section 0 feature table: { u16 type, u16 count, u32 offset }
		var features = new Dictionary<int, (int Count, int Offset)>();
		for ( int i = 0; i < s0Count; i++ )
		{
			var e = d[(infoOffset + i * 8)..];
			features[BinaryPrimitives.ReadUInt16LittleEndian( e )] = (BinaryPrimitives.ReadUInt16LittleEndian( e[2..] ), s0Offset + BinaryPrimitives.ReadInt32LittleEndian( e[4..] ));
		}

		// Section 1 table: { u32 type, u32 offset, u32 length }, type 2 is the vertex/index buffer blob
		int bufferBase = -1;
		for ( int i = 0; i < s1Count; i++ )
		{
			var e = d[(infoOffset + s0Count * 8 + i * 12)..];
			if ( BinaryPrimitives.ReadUInt32LittleEndian( e ) == 2 )
				bufferBase = s1Offset + BinaryPrimitives.ReadInt32LittleEndian( e[4..] );
		}

		var file = new FmdlFile();
		if ( bufferBase < 0 || !features.ContainsKey( 3 ) )
			return file;

		Span<byte> Feature( int type, int index, int stride ) => data.AsSpan( features[type].Offset + index * stride );
		ushort U16( Span<byte> s, int o ) => BinaryPrimitives.ReadUInt16LittleEndian( s[o..] );

		var bufferOffsets = new int[features[14].Count];
		for ( int i = 0; i < bufferOffsets.Length; i++ )
			bufferOffsets[i] = bufferBase + BinaryPrimitives.ReadInt32LittleEndian( Feature( 14, i, 16 )[8..] );

		ulong StrCode( int index ) => BinaryPrimitives.ReadUInt64LittleEndian( Feature( 22, index, 8 ) );
		ulong PathCode( int index ) => BinaryPrimitives.ReadUInt64LittleEndian( Feature( 21, index, 8 ) );

		for ( int m = 0; m < features[3].Count; m++ )
		{
			var mesh = Feature( 3, m, 0x30 );
			int vertexCount = U16( mesh, 10 );
			int firstIndex = BinaryPrimitives.ReadInt32LittleEndian( mesh[16..] );
			int indexCount = BinaryPrimitives.ReadInt32LittleEndian( mesh[20..] );

			var result = new FmdlMesh
			{
				Positions = new V3[vertexCount],
				Normals = new V3[vertexCount],
				Tangents = new V4[vertexCount],
				TexCoords = new V2[vertexCount],
				Indices = new int[indexCount],
				AlphaFlags = mesh[0],
				ShadowFlags = mesh[1],
			};

			// Mesh format assignment -> mesh formats (one interleaved stream each) -> vertex formats (attributes)
			var assignment = Feature( 9, m, 8 );
			int vertexFormat = U16( assignment, 6 );
			for ( int f = 0; f < assignment[0]; f++ )
			{
				var format = Feature( 10, U16( assignment, 4 ) + f, 8 );
				int streamBase = bufferOffsets[format[0]] + BinaryPrimitives.ReadInt32LittleEndian( format[4..] );
				int stride = format[2];

				for ( int a = 0; a < format[1]; a++, vertexFormat++ )
				{
					var attribute = Feature( 11, vertexFormat, 4 );
					byte usage = attribute[0];
					byte type = attribute[1];
					int offset = streamBase + U16( attribute, 2 );
					if ( usage == 0 )
						result.PositionOffset = offset - bufferOffsets[0];

					for ( int v = 0; v < vertexCount; v++ )
					{
						var s = d[(offset + v * stride)..];
						switch ( usage )
						{
							case 0: result.Positions[v] = ReadVector3( s, type ); break;
							case 2: result.Normals[v] = ReadVector3( s, type ); break;
							case 14: result.Tangents[v] = new V4( ReadVector3( s, type ), ReadComponent( s, type, 3 ) ); break;
							case 8: result.TexCoords[v] = new V2( ReadComponent( s, type, 0 ), ReadComponent( s, type, 1 ) ); break;
						}
					}
				}
			}

			var indices = d[(bufferOffsets[^1] + firstIndex * 2)..];
			for ( int i = 0; i < indexCount; i++ )
				result.Indices[i] = U16( indices, i * 2 );

			file.Meshes.Add( result );

			// Material instance -> texture parameters { role StrCode, texture index } -> texture { name, path code }
			if ( !features.ContainsKey( 21 ) || !features.ContainsKey( 22 ) )
				continue;

			var instance = Feature( 4, U16( mesh, 4 ), 16 );
			for ( int t = 0; t < instance[6]; t++ )
			{
				var param = Feature( 7, U16( instance, 8 ) + t, 4 );
				var role = StrCode( U16( param, 0 ) );
				var path = PathCode( U16( Feature( 6, U16( param, 2 ), 4 ), 2 ) );

				if ( role == BaseTexSrgb || (role == BaseTexLin && result.BaseTexture == 0) ) result.BaseTexture = path;
				else if ( role == NormalTex ) result.NormalTexture = path;
				else if ( role == SrmTex ) result.SrmTexture = path;
			}
		}

		return file;
	}

	static V3 ReadVector3( Span<byte> s, byte type ) => new( ReadComponent( s, type, 0 ), ReadComponent( s, type, 1 ), ReadComponent( s, type, 2 ) );

	static float ReadComponent( Span<byte> s, byte type, int i ) => type switch
	{
		1 => BinaryPrimitives.ReadSingleLittleEndian( s[(i * 4)..] ), // R32G32B32_FLOAT
		6 or 7 => (float)BinaryPrimitives.ReadHalfLittleEndian( s[(i * 2)..] ), // R16G16B16A16_FLOAT / R16G16_FLOAT
		_ => throw new InvalidDataException( $"Unsupported FMDL vertex data type {type}" )
	};
}

internal sealed class FmdlMesh
{
	public V3[] Positions;
	public V3[] Normals;
	/// <summary>xyz tangent, w bitangent sign.</summary>
	public V4[] Tangents;
	public V2[] TexCoords;
	public int[] Indices;

	/// <summary>0 opaque; 0x40/0x80 bits set on alpha tested meshes (foliage, fences, decals).</summary>
	public byte AlphaFlags;

	/// <summary>0 casts shadows, 1 doesn't; bit 0x02 is a shadow-only proxy (invisible mesh, visible shadow).</summary>
	public byte ShadowFlags;

	/// <summary>Where the positions start in the vertex buffer, which is how a .geom's collision refers to this mesh.</summary>
	public int PositionOffset;

	/// <summary>QAR hashes of the .ftex files, 0 when absent.</summary>
	public ulong BaseTexture;
	public ulong NormalTexture;
	public ulong SrmTexture;
}
