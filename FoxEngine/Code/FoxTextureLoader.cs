using System;
using System.Buffers.Binary;
using FoxEngine.Formats;

namespace FoxEngine;

internal sealed class FoxTextureLoader( FoxGameMount mount, QarEntryRef entry ) : ResourceLoader<FoxGameMount>
{
	sealed record Pixels( FtexFile Ftex, ImageFormat Format, int Mips, byte[] Data );

	// sRGB byte to linear half, for cube maps: reflections are sampled without sRGB decoding
	static readonly Half[] SrgbToLinear = Enumerable.Range( 0, 256 ).Select( i =>
	{
		float c = i / 255f;
		return (Half)(c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f ));
	} ).ToArray();

	// Decrypting and inflating the pixel data is nearly all of a texture's load time and is safe off the calling thread,
	// so a model reads its textures ahead in parallel (ReadAhead) and Load only creates the texture from the result
	Pixels ahead;
	bool loaded;

	internal void ReadAhead()
	{
		if ( loaded )
			return;

		// A texture that can't be read fails in Load like it always did, not here in the middle of a model's batch
		try { ahead ??= Read(); }
		catch ( Exception ) { }
	}

	/// <summary>Drops read-ahead data that no Load came for.</summary>
	internal void Discard() => ahead = null;

	protected override object Load()
	{
		var pixels = ahead ?? Read();
		ahead = null;
		loaded = true;

		if ( pixels is null )
			return Texture.Black;

		var ftex = pixels.Ftex;
		if ( ftex.IsCube )
			return Texture.CreateCube( ftex.Width, ftex.Height, pixels.Format ).WithMips( pixels.Mips ).WithStaticUsage().WithData( pixels.Data ).Finish();

		// Volumes are single-mip colour grading LUTs
		if ( ftex.Depth > 1 )
			return Texture.CreateVolume( ftex.Width, ftex.Height, ftex.Depth, pixels.Format ).WithData( pixels.Data ).Finish();

		return Texture.Create( ftex.Width, ftex.Height, pixels.Format )
			.WithMips( pixels.Mips )
			.WithStaticUsage()
			.WithData( pixels.Data )
			.Finish();
	}

	/// <summary>The mip chain as the engine wants it, smallest first. Null (and a warning) when it can't be read.</summary>
	Pixels Read()
	{
		var data = entry.ReadAllBytes();
		var ftex = FtexFile.Read( data );

		var format = ftex.PixelFormat switch
		{
			0 => ImageFormat.BGRA8888,
			1 => ImageFormat.I8,
			2 => ImageFormat.DXT1,
			4 => ImageFormat.DXT5,
			_ => ImageFormat.None
		};

		if ( format == ImageFormat.None || (ftex.IsCube && format is not (ImageFormat.DXT1 or ImageFormat.DXT5)) )
		{
			Log.Warning( $"Unsupported FTEX pixel format {ftex.PixelFormat} for {entry.Path}" );
			return null;
		}

		// Non-square chains run past 4px on the short side (1024x256 ends at 4x1), those mips read back black from the GPU: stop at 4
		var mips = ftex.Depth > 1 ? ftex.MipMaps : ftex.MipMaps.Where( m => m.Index == 0 || Math.Min( ftex.Width, ftex.Height ) >> m.Index >= 4 ).ToList();
		int faces = ftex.IsCube ? 6 : 1;

		// Several mips share a data file, read each once
		var files = new Dictionary<byte, byte[]>();
		var pixels = new byte[mips.Sum( m => m.DecompressedSize ) * faces];
		int offset = 0;
		foreach ( var mip in mips.OrderByDescending( m => m.Index ) )
		{
			if ( !files.TryGetValue( mip.FtexsFileNumber, out var file ) )
				files[mip.FtexsFileNumber] = file = mount.ReadFtexsFile( entry, data, mip.FtexsFileNumber );

			if ( file is null )
			{
				Log.Warning( $"Missing .ftexs data for {entry.Path}" );
				return null;
			}

			var output = pixels.AsSpan( offset, mip.DecompressedSize * faces );
			if ( ftex.IsCube ) FtexFile.ReadCubeMip( mip, file, output );
			else FtexFile.ReadMip( mip, file, output );
			offset += output.Length;
		}

		return ftex.IsCube ? LinearCube( ftex, mips, pixels ) : new Pixels( ftex, format, mips.Count, pixels );
	}

	/// <summary>
	/// Fox cube maps are sRGB DXT, envmap probes sample cubes as linear: decode and store them as linear half floats.
	/// Same order as the blocks, smallest mip first and the six faces within each.
	/// </summary>
	static Pixels LinearCube( FtexFile ftex, List<FtexMipMapInfo> mips, byte[] blocks )
	{
		var output = new byte[mips.Sum( m => (ftex.Width >> m.Index) * (ftex.Height >> m.Index) ) * 6 * 8];
		int read = 0, written = 0;
		foreach ( var mip in mips.OrderByDescending( m => m.Index ) )
		{
			int size = Math.Max( 1, ftex.Width >> mip.Index );
			for ( int face = 0; face < 6; face++ )
			{
				var rgba = Dxt.Decode( blocks.AsSpan( read, mip.DecompressedSize ).ToArray(), size, size, ftex.PixelFormat == 4 );
				read += mip.DecompressedSize;
				for ( int i = 0; i < rgba.Length; i++, written += 2 )
					BinaryPrimitives.WriteHalfLittleEndian( output.AsSpan( written ), (i & 3) == 3 ? (Half)(rgba[i] / 255f) : SrgbToLinear[rgba[i]] );
			}
		}

		return new Pixels( ftex, ImageFormat.RGBA16161616F, mips.Count, output );
	}
}
