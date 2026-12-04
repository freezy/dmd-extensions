using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Media;
using LibDmd.Common;
using LibDmd.Output;
using NLog;

// ReSharper disable NonReadonlyMemberInGetHashCode

namespace LibDmd.Frame
{
	/// <summary>
	/// A frame sent without a palette or color.
	/// </summary>RGB24 buffer must be divisible by 3
	public class DmdFrame : BaseFrame, ICloneable, IEqualityComparer<DmdFrame>
	{
#if DEBUG
		public static ulong FrameCount = 0;

		public ulong FrameId = 0;
#endif
		/// <summary>
		/// The frame data, from top left to bottom right.
		/// It's usually one byte per pixel, but three bytes for RGB24.
		/// </summary>
		public byte[] Data { get; protected set; }
		private RetainedBuffer<byte> _snapshotData;

		/// <summary>True when this frame and its pixels are valid only during the receiving callback.</summary>
		public bool IsBorrowed { get; internal set; }

		/// <summary>
		/// These frames are used for colorization and should never be rendered (if they exist, that means
		/// that there also exists a gray-8 frame to be rendered).
		/// </summary>
		public bool IsIdentifyFrame { get; private set; }

		/// <summary>
		/// The bit length of each pixel.
		/// </summary>
		public int BitLength { get; protected set; }

		/// <summary>
		/// The number of colors resulting from <see cref="BitLength"/>.
		/// </summary>
		public int NumColors => (int)Math.Pow(2, BitLength);

		/// <summary>
		/// Converts <see cref="Data"/> to bit planes, which is an array for each color,
		/// where each each pixel is either 0 or 1, 8 pixels per byte.
		/// </summary>
		public byte[][] BitPlanes => FrameUtil.Split(Dimensions, BitLength, Data);

		/// <summary>
		/// The length of every bit plane.
		/// </summary>
		public int BitPlaneLength => Dimensions.Surface / 8;

		public static bool operator == (DmdFrame x, DmdFrame y) => Equals(x, y);
		public static bool operator != (DmdFrame x, DmdFrame y) => !Equals(x, y);

		private static readonly byte[] Gray4ToGray2Mapping = { 0x0, 0x0, 0x0, 0x0, 0x1, 0x1, 0x1, 0x1, 0x2, 0x2, 0x2, 0x2, 0x3, 0x3, 0x3, 0x3 };
		private static readonly byte[] Gray6ToGray2Mapping = { 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0,  0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x1, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x2, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3, 0x3 };
		private static readonly byte[] Gray2ToGray4Mapping = { 0x0, 0x1, 0x4, 0xf };
		private static readonly byte[] Gray6ToGray4Mapping = { 0x0, 0x0, 0x0, 0x0, 0x1, 0x1, 0x1, 0x1, 0x2, 0x2, 0x2, 0x2, 0x3, 0x3, 0x3, 0x3, 0x4, 0x4, 0x4, 0x4, 0x5, 0x5, 0x5, 0x5, 0x6, 0x6, 0x6, 0x6, 0x7, 0x7, 0x7, 0x7, 0x8, 0x8, 0x8, 0x8, 0x9, 0x9, 0x9, 0x9, 0xa, 0xa, 0xa, 0xa, 0xb, 0xb, 0xb, 0xb, 0xc, 0xc, 0xc, 0xc, 0xd, 0xd, 0xd, 0xd, 0xe, 0xe, 0xe, 0xe, 0xf, 0xf, 0xf, 0xf };

		private static readonly ObjectPool Pool = new ObjectPool();
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

		public FrameFormat Format {
			get {
				switch (BitLength) {
					case 2: return FrameFormat.Gray2;
					case 4: return FrameFormat.Gray4;
					case 16: return FrameFormat.Rgb565;
					case 24: return FrameFormat.Rgb24;
					default: throw new InvalidOperationException($"Invalid bit length {BitLength}");
				}
			}
		}

		private bool IsGray => BitLength <= 8;
		private bool IsRgb24 => BitLength == 24;
		private bool IsRgb565 => BitLength == 16;

		public int BytesPerPixel => BitLength <= 8 ? 1 : BitLength / 8;

		#region Constructors

		public DmdFrame()
		{
		}

		public DmdFrame(int width, int height, int bitLength) : this(new Dimensions(width, height), bitLength)
		{
		}

		public DmdFrame(Dimensions dim, int bitLength)
		{
#if DEBUG
			FrameId = FrameCount++;
#endif
			Dimensions = dim;
			BitLength = bitLength;
			Data = new byte[dim.Surface * BytesPerPixel];
		}

		public DmdFrame(Dimensions dim, byte[] data, int bitLength)
		{
#if DEBUG
			FrameId = FrameCount++;
#endif

			Dimensions = dim;
			Data = data;
			BitLength = bitLength;

#if DEBUG
			AssertData();
#endif
		}

		public DmdFrame(int width, int height, byte[] data, int bitLength)
		{
#if DEBUG
			FrameId = FrameCount++;
#endif

			Dimensions = new Dimensions(width, height);
			Data = data;
			BitLength = bitLength;

#if DEBUG
			AssertData();
#endif
		}

		#endregion

		#region Update

		/// <summary>Copy pixels and metadata into storage owned by this frame, reusing it when the size matches.</summary>
		/// <remarks>Use a separate instance for each simultaneously retained frame. This copies grayscale/RGB data;
		/// use ColoredFrame.Update(ColoredFrame) to retain a palette as well.</remarks>
		public DmdFrame CopyFrom(DmdFrame frame)
		{
			var data = _snapshotData.Get(frame.Data.Length);
			Buffer.BlockCopy(frame.Data, 0, data, 0, frame.Data.Length);
			return Update(frame.Dimensions, data, frame.BitLength, frame.IsIdentifyFrame);
		}

		public DmdFrame Update(DmdFrame frame)
		{
			Dimensions = frame.Dimensions;
			Data = frame.Data;
			BitLength = frame.BitLength;
			IsIdentifyFrame = frame.IsIdentifyFrame;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		public DmdFrame Update(byte[] data, int bitLength)
		{
			Data = data;
			BitLength = bitLength;
			IsIdentifyFrame = false;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		public DmdFrame Update(Dimensions dim, byte[] data, int bitLength, bool isIdentifyFrame = false)
		{
			Dimensions = dim;
			Data = data;
			BitLength = bitLength;
			IsIdentifyFrame = isIdentifyFrame;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		public DmdFrame Update(Dimensions dim, byte[] data)
		{
			Dimensions = dim;
			Data = data;
			IsIdentifyFrame = false;

#if DEBUG
			AssertData();
#endif
			return this;
		}

		#endregion

		#region Transfers

		public void CopyPlanesTo(byte[] dest, int offset)
		{
			var planeSize = Dimensions.Surface / 8;
			for (var plane = 0; plane < BitLength; plane++) {
				for (var b = 0; b < planeSize; b++) {
					byte packed = 0;
					for (var bit = 0; bit < 8; bit++) {
						packed |= (byte)(((Data[b * 8 + bit] >> plane) & 1) << bit);
					}
					dest[offset + plane * planeSize + b] = packed;
				}
			}
		}

		public void CopyDataTo(byte[] dest, int offset)
		{
			Buffer.BlockCopy(Data, 0, dest, offset, Data.Length);
		}

		#endregion

		#region Utilities

		public DmdFrame Resize(Dimensions dim, int bitLength)
		{
			Dimensions = dim;
			BitLength = bitLength;
			Data = new byte[Dimensions.Surface * BytesPerPixel];
			return this;
		}

		public DmdFrame Clear()
		{
			Data = new byte[Dimensions.Surface * BytesPerPixel];
			return this;
		}

		private static string PlaneName(int p)
		{
			switch (p) {
				case 0: return "RED";
				case 1: return "GREEN";
				case 2: return "BLUE";
				default: return "PLANE " + p;
			}
		}

#if DEBUG
		protected void AssertData()
		{
			if (Dimensions.Surface * BytesPerPixel != Data.Length) {
				throw new ArgumentException($"Data length of frame {FrameId} does not match dimensions and bit length: {Dimensions} * {BytesPerPixel} = {Dimensions.Surface} * {BytesPerPixel} != {Data.Length}.");
			}
		}
#endif

		#endregion

		#region Conversions

		/// <summary>
		/// Converts this frame to gray2.
		/// </summary>
		/// <returns>This frame, converted to gray2.</returns>
		/// <exception cref="ArgumentException">If frame is already gray2</exception>
		public DmdFrame ConvertToGray2()
		{
			using (Profiler.Start("DmdFrame.ConvertToGray2")) {

				switch (BitLength) {
					case 2:
						throw new ArgumentException("Frame is already gray2.");
					case 4:
						return Update(FrameUtil.ConvertGrayToGray(Data, Gray4ToGray2Mapping), 2);
					case 6:
						return Update(FrameUtil.ConvertGrayToGray(Data, Gray6ToGray2Mapping), 2);
					case 8:
						return Update(FrameUtil.ConvertGray8ToGray(Data, 2), 2);
					case 16:
						return Update(ImageUtil.ConvertRgb565ToGray(Dimensions, Data, 4), 2);
					case 24:
						return Update(ImageUtil.ConvertToGray(Dimensions, Data, 4), 2);
					default:
						throw new ArgumentException("Invalid bit length.");
				}
			}
		}

		/// <summary>
		/// Converts this frame to gray4.
		/// </summary>
		/// <returns>This frame, converted to gray4.</returns>
		/// <exception cref="ArgumentException">If frame is already gray4</exception>
		public DmdFrame ConvertToGray4()
		{
			using (Profiler.Start("DmdFrame.ConvertToGray4")) {

				switch (BitLength) {
					case 2:
					case 3:
						return Update(FrameUtil.ConvertGrayToGray(Data, Gray2ToGray4Mapping), 4);
					case 4:
						throw new ArgumentException("Frame is already gray4.");
					case 6:
						return Update(FrameUtil.ConvertGrayToGray(Data, Gray6ToGray4Mapping), 4);
					case 8:
						return Update(FrameUtil.ConvertGray8ToGray(Data, 4), 4);
					case 16:
						return Update(ImageUtil.ConvertRgb565ToGray(Dimensions, Data, 16), 4);
					case 24:
						return Update(ImageUtil.ConvertToGray(Dimensions, Data, 16), 4);
					default:
						throw new ArgumentException($"Invalid bit length ({BitLength}).");
				}
			}
		}

#if !LIBDMD_CORE
		/// <summary>
		/// Converts this gray frame to Bitmap.
		/// </summary>
		/// <param name="palette">Palette to use for conversion</param>
		/// <returns>New bitmap frame</returns>
		public BmpFrame ConvertGrayToBmp(Color[] palette) => ConvertGrayToRgb24(palette).ConvertRgbToBmp();

		/// <summary>
		/// Converts this RGB frame to Bitmap.
		/// </summary>
		/// <returns>New bitmap frame</returns>
		/// <exception cref="ArgumentException">Thrown if executed on a grayscale frame</exception>
		public BmpFrame ConvertRgbToBmp()
		{
			using (Profiler.Start("DmdFrame.ConvertRgbToBmp")) {

#if DEBUG
				if (!IsRgb24 && !IsRgb565) {
					throw new ArgumentException("Cannot convert from gray to bitmap. Convert to RGB24 or RGB565 first.");
				}
#endif
				return IsRgb24
					? new BmpFrame(ImageUtil.ConvertFromRgb24(Dimensions, Data))
					: new BmpFrame(ImageUtil.ConvertFromRgb565(Dimensions, Data));
			}
		}
#else
		// Cross-platform core: bitmap conversion isn't ported. Stubs keep the signatures
		// RenderGraph references; they are never reached (no bitmap destination is wired up).
		public BmpFrame ConvertGrayToBmp(Color[] palette) => throw new NotSupportedException("Bitmap frames are not supported in LibDmd.Core.");
		public BmpFrame ConvertRgbToBmp() => throw new NotSupportedException("Bitmap frames are not supported in LibDmd.Core.");
#endif

		/// <summary>
		/// Converts a grayscale frame to RGB24.
		/// </summary>
		///
		/// <param name="palette">Palette, must cover the bit length of the frame.</param>
		/// <returns>This updated instance.</returns>
		/// <exception cref="ArgumentException">If this frame already is RGB24, or palette doesn't match bit length.</exception>
		public DmdFrame ConvertGrayToRgb24(Color[] palette) => ConvertGrayToRgb(palette, 3);

		/// <summary>
		/// Converts a grayscale frame to RGB565.
		/// </summary>
		///
		/// <param name="palette">Palette, must cover the bit length of the frame.</param>
		/// <returns>This updated instance.</returns>
		/// <exception cref="ArgumentException">If this frame already is RGB24, or palette doesn't match bit length.</exception>
		public DmdFrame ConvertGrayToRgb565(Color[] palette) => ConvertGrayToRgb(palette, 2);

		/// <summary>
		/// Converts a grayscale frame to RGB16 or RGB24.
		/// </summary>
		///
		/// <param name="palette">Palette, must cover the bit length of the frame.</param>
		/// <param name="bytesPerPixel">Number of RGB bytes per pixel. 2 or 3.</param>
		/// <returns>This updated instance.</returns>
		/// <exception cref="ArgumentException">If this frame already is RGB24, or palette doesn't match bit length.</exception>
		private DmdFrame ConvertGrayToRgb(Color[] palette, int bytesPerPixel)
		{
			using (Profiler.Start("DmdFrame.ConvertGrayToRgb")) {

#if DEBUG
				if (!IsGray) {
					throw new ArgumentException($"Cannot convert a {BitLength}-bit frame to RGB{bytesPerPixel * 8}.");
				}

				if (BitLength != bytesPerPixel && palette.Length.GetBitLength() != BitLength) {
					throw new ArgumentException($"Cannot convert a {BitLength}-bit frame with {palette.Length} colors to RGB{bytesPerPixel * 8}.");
				}
#endif

				Data = ColorUtil.ColorizeRgb(Dimensions, Data, palette, bytesPerPixel);
				BitLength = bytesPerPixel * 8;

#if DEBUG
				AssertData();
#endif

				return this;
			}
		}

		public DmdFrame ConvertRgb565ToRgb24()
		{
			using (Profiler.Start("DmdFrame.ConvertRgb565ToRgb24")) {

#if DEBUG
				if (BitLength != 16) {
					throw new ArgumentException("Cannot convert non-RGB565 frame to RGB24.");
				}
#endif
				Data = ColorUtil.ConvertRgb565ToRgb24(Dimensions, Data);
				BitLength = 24;

#if DEBUG
				AssertData();
#endif

				return this;
			}
		}

		public ColoredFrame ConvertGray8ToColoredGray6(Color[] palette)
		{
			using (Profiler.Start("DmdFrame.ConvertGray8ToColoredGray")) {

#if DEBUG
				if (BitLength != 8) {
					throw new ArgumentException("Cannot convert non-Gray8 frame to Colored Gray 6.");
				}
#endif
				return FrameBufferPool.Create(Dimensions, FrameUtil.ConvertGray8ToGray(Data, 6), palette);
			}
		}

		public DmdFrame ConvertRgb24ToRgb565()
		{
			using (Profiler.Start("DmdFrame.ConvertRgb24ToRgb565")) {

#if DEBUG
				if (BitLength != 24) {
					throw new ArgumentException("Cannot convert non-RGB24 frame to RGB565.");
				}
#endif
				Data = ColorUtil.ConvertRgb24ToRgb565(Dimensions, Data);
				BitLength = 16;

#if DEBUG
				AssertData();
#endif

				return this;
			}
		}

		#endregion

		#region Transformations

		/// <summary>
		/// Up- or downscales image, and flips if necessary.
		/// </summary>
		///
		/// <remarks>
		/// Images are actually never upscaled, if the source image is smaller than destination frame, it gets centered.
		/// Downscaling is done depending on the render graph's `Resize` setting.
		/// </remarks>
		/// <param name="renderGraph">Render graph reference to retrieve flipping and resizing config</param>
		/// <param name="dest">The destination we're transforming for.</param>
		/// <param name="targetDim">The destination dimensions we're transforming to.</param>
		/// <returns></returns>
		public DmdFrame TransformGray(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
		{
			using (Profiler.Start("DmdFrame.TransformGray")) {
				var rotatableDest = dest as IRotatableDestination;
				int rotation = rotatableDest?.Rotation ?? 0;

				if (targetDim == Dimensions.Dynamic) {
					var multiDest = dest as IMultiSizeDestination;
					targetDim = multiDest != null ? GetTargetDimensions(multiDest) : Dimensions;
				}

				if (rotation == 0) {
					if (Dimensions == targetDim) {
						// just flip
						Data = TransformationUtil.Flip(Dimensions, BytesPerPixel, Data, renderGraph.FlipHorizontally, renderGraph.FlipVertically);
						return this;
					}

					// perf: if no flipping these cases can easily done on the byte array directly
					if (!renderGraph.FlipHorizontally && !renderGraph.FlipVertically) {
						// copy whole block if only vertical padding
						if (Dimensions.Width == targetDim.Width && Dimensions.Height < targetDim.Height) {
							return Update(targetDim, CenterVertically(targetDim, Data, BytesPerPixel), BitLength);
						}

						// copy line by line if centering image
						if (Dimensions.FitsInto(targetDim)) {
							return Update(targetDim, CenterFrame(targetDim, Data, BytesPerPixel), BitLength);
						}
					}
				}
#if !LIBDMD_CORE
				// otherwise, convert to bitmap, resize, convert back.
				var bmp = ImageUtil.ConvertFrom(BitLength, Dimensions, Data, 0, 1, 1);
				var transformedBmp = TransformationUtil.Transform(bmp, targetDim, renderGraph.Resize, 
					renderGraph.FlipHorizontally, renderGraph.FlipVertically, rotation);

				var transformedFrame = ImageUtil.ConvertTo(BitLength, transformedBmp);
				// The rotation can change(swap) width and height
				var transformedDim =
					new Dimensions(transformedBmp.PixelWidth, transformedBmp.PixelHeight);

				return Update(transformedDim, transformedFrame, BitLength);
#else
				// Cross-platform core: bitmap-based arbitrary resize isn't ported yet. Center/pad
				// is handled above; for a genuine down-scale, return unchanged (matched sizes are
				// expected in the Phase-0 pipeline).
				return this;
#endif
			}
		}
		
		public DmdFrame TransformRgb24(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
		{
			using (Profiler.Start("DmdFrame.TransformRgb24")) {
				var rotatableDest = dest as IRotatableDestination;
				int rotation = rotatableDest?.Rotation ?? 0;

				if (targetDim == Dimensions.Dynamic) {
					var multiDest = dest as IMultiSizeDestination;
					targetDim = multiDest != null ? GetTargetDimensions(multiDest) : Dimensions;
				}

				if (rotation == 0) {
					if (Dimensions == targetDim) {
						// just flip
						Data = TransformationUtil.Flip(Dimensions, BytesPerPixel, Data, renderGraph.FlipHorizontally, renderGraph.FlipVertically);
						return this;
					}

					// perf: if no flipping these cases can easily done on the byte array directly
					if (!renderGraph.FlipHorizontally && !renderGraph.FlipVertically) {
						// copy whole block if only vertical padding
						if (Dimensions.Width == targetDim.Width && Dimensions.Height < targetDim.Height) {
							return Update(targetDim, CenterVertically(targetDim, Data, BytesPerPixel), BitLength);
						}

						// copy line by line if centering image
						if (Dimensions.FitsInto(targetDim)) {
							return Update(targetDim, CenterFrame(targetDim, Data, BytesPerPixel), BitLength);
						}
					}
				}

#if !LIBDMD_CORE
				// resize
				var bmp = ImageUtil.ConvertFromRgb24(Dimensions, Data);
				var transformedBmp = TransformationUtil.Transform(bmp, targetDim, renderGraph.Resize,
					renderGraph.FlipHorizontally, renderGraph.FlipVertically, rotation);

				var transformedFrame = ImageUtil.ConvertToRgb24(transformedBmp);
				// The rotation can change(swap) width and height
				var transformedDim = new Dimensions(transformedBmp.PixelWidth, transformedBmp.PixelHeight);

				return FrameBufferPool.Create(transformedDim, transformedFrame, 24);
#else
				// Cross-platform core: bitmap-based resize isn't ported yet (matched sizes expected).
				return this;
#endif
			}
		}

		public DmdFrame TransformRgb565(RenderGraph renderGraph, IDestination dest, Dimensions targetDim)
		{
			using (Profiler.Start("DmdFrame.TransformRgb565")) {
				var rotatableDest = dest as IRotatableDestination;
				var rotation = rotatableDest?.Rotation ?? 0;

				if (targetDim == Dimensions.Dynamic) {
					var multiDest = dest as IMultiSizeDestination;
					targetDim = multiDest != null ? GetTargetDimensions(multiDest) : Dimensions;
				}

				if (rotation == 0) {
					if (Dimensions == targetDim) {
						// just flip
						Data = TransformationUtil.Flip(Dimensions, BytesPerPixel, Data, renderGraph.FlipHorizontally, renderGraph.FlipVertically);
						return this;
					}

					// perf: if no flipping these cases can easily done on the byte array directly
					if (!renderGraph.FlipHorizontally && !renderGraph.FlipVertically) {
						// copy whole block if only vertical padding
						if (Dimensions.Width == targetDim.Width && Dimensions.Height < targetDim.Height) {
							return Update(targetDim, CenterVertically(targetDim, Data, BytesPerPixel), BitLength);
						}

						// copy line by line if centering image
						if (Dimensions.FitsInto(targetDim)) {
							return Update(targetDim, CenterFrame(targetDim, Data, BytesPerPixel), BitLength);
						}
					}
				}
#if !LIBDMD_CORE
				// resize
				var bmp = ImageUtil.ConvertFromRgb565(Dimensions, Data);
				var transformedBmp = TransformationUtil.Transform(bmp, targetDim, renderGraph.Resize, renderGraph.FlipHorizontally,
					renderGraph.FlipVertically, rotation);
				
				var transformedFrame = ImageUtil.ConvertToRgb565(transformedBmp);
				// The rotation can change(swap) width and height
				var transformedDim = new Dimensions(transformedBmp.PixelWidth, transformedBmp.PixelHeight);

				return FrameBufferPool.Create(transformedDim, transformedFrame, 16);
#else
				// Cross-platform core: bitmap-based resize isn't ported yet (matched sizes expected).
				return this;
#endif
			}
		}

		/// <summary>
		/// Up-scales the frame with the given algorithm, if the destination allows it.
		/// </summary>
		/// <param name="fixedDest">The fixed destination, null if dynamic. If fixed, DmdAllowHdScaling must be true, and the dimensions must be greater or equal the double of the frame size.</param>
		/// <param name="scalerMode">If and how to scale</param>
		/// <returns>Updated frame instance</returns>
		/// <exception cref="ArgumentException"></exception>
		public DmdFrame TransformHdScaling(IFixedSizeDestination fixedDest, ScalerMode scalerMode)
		{
			using (Profiler.Start("DmdFrame.TransformHdScaling")) {

				// skip if disabled
				if (scalerMode == ScalerMode.None) {
					return this;
				}

				// if destination doesn't allow scaling (e.g. pup), return
				if (fixedDest != null && !fixedDest.DmdAllowHdScaling) {
					return this;
				}

				// if double of frame size doesn't fit into destination, return
				if (fixedDest != null && !(Dimensions * 2).FitsInto(fixedDest.FixedSize)) {
					return this;
				}

				// if source is already > 128x32, return
				if (Dimensions > Dimensions.Standard) {
					return this;
				}

				return TransformHdScaling(scalerMode);
			}
		}

		public DmdFrame TransformHdScaling(ScalerMode scalerMode)
		{
			using (Profiler.Start("DmdFrame.TransformHdScaling")) {

				switch (scalerMode) {
					case ScalerMode.None:
						return this;

					case ScalerMode.Doubler:
						switch (BitLength) {
							case 24: return Update(Dimensions * 2, FrameUtil.ScaleDouble(Dimensions, Data, 3));
							case 16: return Update(Dimensions * 2, FrameUtil.ScaleDouble(Dimensions, Data, 2));
							default: return Update(Dimensions * 2, FrameUtil.ScaleDouble(Dimensions, Data, 1));
						}

					case ScalerMode.Scale2x:
						switch (BitLength) {
							case 24: return Update(Dimensions * 2, FrameUtil.Scale2X(Dimensions, Data, 3));
							case 16: return Update(Dimensions * 2, FrameUtil.Scale2X(Dimensions, Data, 2));
							default: return Update(Dimensions * 2, FrameUtil.Scale2X(Dimensions, Data, 1));
						}

					default:
						throw new ArgumentOutOfRangeException(nameof(scalerMode), scalerMode, null);
				}
			}
		}

		#endregion

		#region Equality

		public override bool Equals(object obj)
		{
			if (ReferenceEquals(null, obj)) {
				return false;
			}

			if (ReferenceEquals(this, obj)) {
				return true;
			}

			if (obj.GetType() != this.GetType()) {
				return false;
			}

			return Equals(this, (DmdFrame)obj);
		}

		public override int GetHashCode()
		{
			unchecked {
				var hashCode = Dimensions.GetHashCode();
				hashCode = (hashCode * 397) ^ BitLength;
				hashCode = (hashCode * 397) ^ (Data != null ? Data.GetHashCode() : 0);
				return hashCode;
			}
		}

		/// <summary>
		/// Checks whether frame data and bit length are both equal.
		/// </summary>
		/// <param name="a">First frame to compare</param>
		/// <param name="b">Second frame to compare</param>
		/// <returns>True if data and bit length are identical, false otherwise.</returns>
		private static bool Equals(DmdFrame a, DmdFrame b)
		{
			if (ReferenceEquals(null, a) && ReferenceEquals(null, b)) {
				return true;
			}
			if (ReferenceEquals(null, a)) {
				return false;
			}
			if (ReferenceEquals(null, b)) {
				return false;
			}
			if (ReferenceEquals(a, b)) {
				return true;
			}
			return a.BitLength == b.BitLength && a.Dimensions == b.Dimensions && FrameUtil.CompareBuffersFast(a.Data, b.Data);
		}

		bool IEqualityComparer<DmdFrame>.Equals(DmdFrame x, DmdFrame y) => Equals(x, y);
		int IEqualityComparer<DmdFrame>.GetHashCode(DmdFrame obj) => obj.GetHashCode();

		#endregion

		#region Overrides

		/// <summary>
		/// Flat-clones the frame (i.e. the data is still the same, but now you
		/// can replace it without affecting other references of the frame).
		/// </summary>
		/// <returns></returns>
		public object Clone() => new DmdFrame(Dimensions, Data, BitLength) { IsBorrowed = IsBorrowed, IsIdentifyFrame = IsIdentifyFrame };

		public DmdFrame CloneFrame() => new DmdFrame(Dimensions, Data, BitLength);

		public override string ToString()
		{
			var sb = new StringBuilder();
			sb.AppendLine($"DMD Frame {Dimensions}@{BitLength} ({Data.Length} bytes):");
			if (BitLength <= 4) {
				for (var y = 0; y < Dimensions.Height; y++) {
					for (var x = 0; x < Dimensions.Width; x++) {
						sb.Append(Data[y * Dimensions.Width + x].ToString("X"));
					}
					sb.AppendLine();
				}
			} else if (BitLength <= 8) {
				for (var y = 0; y < Dimensions.Height; y++) {
					for (var x = 0; x < Dimensions.Width; x++) {
						sb.Append(Data[y * Dimensions.Width + x].ToString("X2") + " ");
					}
					sb.AppendLine();
				}
			} else if (BitLength == 16) {
				for (var y = 0; y < Dimensions.Height; y++) {
					for (var x = 0; x < Dimensions.Width; x++) {
						sb.Append(Data[y * Dimensions.Width * 2 + x * 2].ToString("X2"));
						sb.Append(Data[y * Dimensions.Width * 2 + x * 2 + 1].ToString("X2"));
						sb.Append(" ");
					}
					sb.AppendLine();
				}
			} else if (BitLength == 24) {
				for (var p = 0; p < 3; p++) {
					sb.AppendLine($"::{PlaneName(p)}::");
					for (var y = 0; y < Dimensions.Height; y++) {
						for (var x = 0; x < Dimensions.Width; x++) {
							sb.Append(Data[y * Dimensions.Width * 3 + x * 3 + p].ToString("X2") + " ");
						}
						sb.AppendLine();
					}
				}
			} else {
				throw new ArgumentException("Cannot print frame with bit length " + BitLength);
			}
			return sb.ToString();
		}

		#endregion

		#region Pool

		private class ObjectPool
		{
			private readonly ConcurrentBag<DmdFrame> _objects = new ConcurrentBag<DmdFrame>();

			public DmdFrame Get()
			{
				var f = _objects.TryTake(out DmdFrame item) ? item : new DmdFrame();
#if DEBUG
				f.FrameId = FrameCount++;
#endif
				return f;
			}

			public void Return(DmdFrame item) => _objects.Add(item);
		}

		public static DmdFrame GetFromPool() => Pool.Get();
		public void ReturnToPool() => Pool.Return(this);

		#endregion

		#region Debug

		public void Dump(string path, string prefix = null)
		{
			using (StreamWriter sw = File.Exists(path) ? File.AppendText(path) : File.CreateText(path)) {
				if (prefix != null) {
					sw.WriteLine(prefix);
				}
				sw.WriteLine(ToString());
			}
		}

		public uint DataHash()
		{
			const uint fnvPrime = 16777619;
			uint hash = 2166136261;

			for (int i = 0; i < Data.Length; i++)
			{
				hash ^= Data[i];
				hash *= fnvPrime;
			}

			// Final avalanche (mix bits for better distribution)
			hash += hash << 13;
			hash ^= hash >> 7;
			hash += hash << 3;
			hash ^= hash >> 17;
			hash += hash << 5;

			return hash;
		}

		#endregion
	}
}
