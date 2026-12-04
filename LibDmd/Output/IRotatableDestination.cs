using LibDmd.Frame;

namespace LibDmd.Output
{
	/// <summary>
	/// Output devices implementing this interface may require that
	/// the source be rotated before rendering.
	/// </summary>
	public interface IRotatableDestination
	{
		/// <summary>
		/// Rotate the source clockwise <value>rotation</value> degrees before
		/// rendering to this destination.
		/// </summary>
		int Rotation { get; set; }
	}
}
