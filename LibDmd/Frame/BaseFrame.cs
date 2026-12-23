using System;
using LibDmd.Output;
using LibDmd.Common;

namespace LibDmd.Frame
{
	public abstract class BaseFrame
	{
		public Dimensions Dimensions { get; protected set; }

		protected Dimensions GetTargetDimensions(Dimensions dim, IFixedSizeDestination fixedDest, IMultiSizeDestination multiDest)
		{
			if (fixedDest == null && multiDest == null) {
				return dim;
			}

			if (fixedDest != null) {
				return fixedDest.FixedSize;
			}

			// Pick the smallest available size that is greater than or equal
			// to dim.  Pick the largest available size if none are.
			Dimensions? maxDim = null;
			Dimensions? nextLargerDim = null;
			foreach (var multiDim in multiDest.Sizes)
			{
				if (multiDim == dim || multiDim == Dimensions.Dynamic) {
					// Perfect match
					return dim;
				}

				if (dim.FitsInto(multiDim) && (nextLargerDim == null || multiDim < nextLargerDim)) {
					nextLargerDim = multiDim;
				}

				maxDim = maxDim == null || multiDim > maxDim ? multiDim : maxDim;
			}
			if (maxDim == null) {
				// multiDest.Sizes was empty.
				// Maybe we should throw here...
				return dim;
			}
			return nextLargerDim ?? maxDim.Value;
		}
		
		public byte[] CenterFrame(Dimensions targetDim, byte[] data, int bytesPerPixel)
		{
			var padX = (targetDim.Width - Dimensions.Width) / 2;
			var padY = (targetDim.Height - Dimensions.Height) / 2;
			var frameData = FrameBufferPool.Allocate<byte>(targetDim.Surface * bytesPerPixel);
			var ySrc = 0;
			for (var yDest = padY; yDest < padY + Dimensions.Height; yDest++) {
				Buffer.BlockCopy(
					data,
					ySrc * Dimensions.Width * bytesPerPixel,
					frameData,
					(yDest * targetDim.Width + padX) * bytesPerPixel,
					Dimensions.Width * bytesPerPixel
				);
				ySrc++;
			}
		
			return frameData;
		}
		
		protected byte[] CenterVertically(Dimensions targetDim, byte[] data, int bytesPerPixel)
		{
			var padY = (targetDim.Height - Dimensions.Height) / 2;
			var transformedFrameData = FrameBufferPool.Allocate<byte>(targetDim.Surface * bytesPerPixel);
			Buffer.BlockCopy(
				data,
				0,
				transformedFrameData,
				padY * targetDim.Width * bytesPerPixel,
				data.Length
			);
			return transformedFrameData;
		}
	}
}
