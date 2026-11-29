using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using V4 = System.Numerics.Vector4;

namespace FoxEngine.Formats;

/// <summary>
/// Fox2 entity file (FoxTool layout). Class/property names are StrCode64 hashes, string values are
/// StrCode64 hashes resolved through the literal table at the end of the file.
/// </summary>
internal sealed class Fox2File
{
	public List<Fox2Entity> Entities { get; } = new();
	public Dictionary<uint, Fox2Entity> ByAddress { get; } = new();
	public Dictionary<ulong, string> Strings { get; } = new();

	public static Fox2File Read( byte[] data )
	{
		var d = data.AsSpan();
		if ( BinaryPrimitives.ReadUInt32LittleEndian( d ) != 0x786f62f2 )
			throw new InvalidDataException( "Not a fox2 file" );

		var file = new Fox2File();
		int count = BinaryPrimitives.ReadInt32LittleEndian( d[8..] );
		int pos = 32;

		for ( int i = 0; i < count; i++ )
		{
			// { i16 headerSize, i16, i16, u32 magic, u32 address, u32, i32, i32, i16 version, u64 class, u16 static, u16 dynamic, i32, i32, i32 }
			var e = d[pos..];
			var entity = new Fox2Entity
			{
				Address = BinaryPrimitives.ReadUInt32LittleEndian( e[10..] ),
				Class = BinaryPrimitives.ReadUInt64LittleEndian( e[28..] ),
			};
			int properties = BinaryPrimitives.ReadUInt16LittleEndian( e[36..] ) + BinaryPrimitives.ReadUInt16LittleEndian( e[38..] );
			pos = Align( pos + 52 );

			for ( int p = 0; p < properties; p++ )
			{
				var h = d[pos..];
				var name = BinaryPrimitives.ReadUInt64LittleEndian( h );
				var type = h[8];
				var container = h[9];
				int valueCount = BinaryPrimitives.ReadInt16LittleEndian( h[10..] );
				pos += 32;

				// String maps prefix each value with a u64 key hash and align it to 16
				bool stringMap = container == 2;
				var values = new object[valueCount];
				for ( int v = 0; v < valueCount; v++ )
				{
					if ( stringMap ) pos += 8;
					values[v] = ReadValue( d, ref pos, type );
					if ( stringMap ) pos = Align( pos );
				}

				pos = Align( pos );
				entity.Properties[name] = new Fox2Property( type, values );
			}

			file.Entities.Add( entity );
			file.ByAddress[entity.Address] = entity;
		}

		// Literal table: { u64 hash, i32 length, char[length] } until hash == 0
		while ( pos + 8 <= d.Length )
		{
			var hash = BinaryPrimitives.ReadUInt64LittleEndian( d[pos..] );
			if ( hash == 0 ) break;
			int length = BinaryPrimitives.ReadInt32LittleEndian( d[(pos + 8)..] );
			file.Strings[hash] = Encoding.UTF8.GetString( d.Slice( pos + 12, length ) );
			pos += 12 + length;
		}

		return file;
	}

	static int Align( int pos ) => (pos + 15) & ~15;

	static float F( Span<byte> s, int i ) => BinaryPrimitives.ReadSingleLittleEndian( s[(i * 4)..] );

	static object ReadValue( Span<byte> d, ref int pos, byte type )
	{
		var s = d[pos..];
		(object value, int size) = type switch
		{
			0 => ((object)(long)(sbyte)s[0], 1),
			1 => ((long)s[0], 1),
			2 => ((long)BinaryPrimitives.ReadInt16LittleEndian( s ), 2),
			3 => ((long)BinaryPrimitives.ReadUInt16LittleEndian( s ), 2),
			4 => ((long)BinaryPrimitives.ReadInt32LittleEndian( s ), 4),
			5 => ((long)BinaryPrimitives.ReadUInt32LittleEndian( s ), 4),
			6 or 7 or 11 or 12 or 13 or 20 or 21 => (BinaryPrimitives.ReadUInt64LittleEndian( s ), 8), // ints64, string/path/ptr hashes
			8 => (F( s, 0 ), 4),
			9 => (BinaryPrimitives.ReadDoubleLittleEndian( s ), 8),
			10 => (s[0] != 0, 1),
			14 or 15 or 16 or 19 => (new V4( F( s, 0 ), F( s, 1 ), F( s, 2 ), F( s, 3 ) ), 16), // vector3 (padded), vector4, quat, color
			17 => (new[] { F( s, 0 ), F( s, 1 ), F( s, 2 ), F( s, 3 ), F( s, 4 ), F( s, 5 ), F( s, 6 ), F( s, 7 ), F( s, 8 ) }, 36),
			18 => (new[] { F( s, 0 ), F( s, 1 ), F( s, 2 ), F( s, 3 ), F( s, 4 ), F( s, 5 ), F( s, 6 ), F( s, 7 ), F( s, 8 ), F( s, 9 ), F( s, 10 ), F( s, 11 ), F( s, 12 ), F( s, 13 ), F( s, 14 ), F( s, 15 ) }, 64),
			22 => (BinaryPrimitives.ReadUInt64LittleEndian( s[24..] ), 32), // entity link: package/archive/name hashes, then handle
			24 => (new V4( F( s, 0 ), F( s, 1 ), F( s, 2 ), 0 ), 16), // wide vector3
			_ => throw new InvalidDataException( $"Unsupported fox2 data type {type}" )
		};

		pos += size;
		return value;
	}
}

internal sealed class Fox2Entity
{
	public uint Address;
	public ulong Class;
	public Dictionary<ulong, Fox2Property> Properties { get; } = new();

	public T Get<T>( string name, int index = 0 ) =>
		Properties.TryGetValue( FoxHashing.StrCode64( name ), out var p ) && index < p.Values.Length && p.Values[index] is T value ? value : default;
}

internal sealed record Fox2Property( byte Type, object[] Values );
