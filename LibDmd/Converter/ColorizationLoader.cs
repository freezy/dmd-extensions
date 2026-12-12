using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using LibDmd.Common;
using LibDmd.Converter.Plugin;
using LibDmd.DmdDevice;
using NLog;

namespace LibDmd.Converter.Vni
{
	public class ColorizationLoader
	{
		private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
		private readonly string _altcolorPath;

		public ColorizationLoader()
		{
			_altcolorPath = PathUtil.GetVpmFolder("altcolor", "[serum]");
		}

		public AbstractConverter LoadSerum(string gameName, ScalerMode scalerMode)
		{
			if (_altcolorPath == null) {
				return null;
			}

			var altColorDir = new DirectoryInfo(Path.Combine(_altcolorPath, gameName));
			var serumName = gameName + ".cROMc";
			var serumPath = altColorDir.Exists
				? altColorDir.EnumerateFiles()
					.FirstOrDefault(file => file.Name.Equals(serumName, StringComparison.OrdinalIgnoreCase))?.FullName
				: null;
			if (serumPath == null) {
				Logger.Info($"[serum] No {serumName} found in {altColorDir.FullName}.");
				Analytics.Instance.ClearColorizer();
				return null;
			}

			try {
				Logger.Info($"[serum] Loading {serumPath}. Unsigned files in the 3.0 format take 30 seconds longer to load.");
				var serum = new Serum.Serum(_altcolorPath, gameName, scalerMode);
				if (serum.IsLoaded) {
					Logger.Info($"[serum] Serum colorizer v{Serum.Serum.GetVersion()} initialized.");
					Logger.Info($"[serum] Loaded {serum.ColorizationVersion} colorization at {serumPath}.");
					Analytics.Instance.SetColorizer("Serum");
					return serum;
				}
				serum.Dispose();
				Logger.Warn($"[serum] Could not load {serumPath}. Check that it is a Serum v2 colorization compatible with libserum 3.");

			} catch (Exception e) {
				Logger.Warn(e, "[serum] Error initializing colorizer: {0}", e.Message);
			}

			Analytics.Instance.ClearColorizer();
			return null;
		}

		public AbstractConverter LoadVniColorizer(string gameName, ScalerMode scalerMode, string vniKey)
		{
			if (_altcolorPath == null) {
				Analytics.Instance.ClearColorizer();
				return null;
			}

			var loader = new VniLoader(_altcolorPath, gameName);
			if (!loader.FilesExist) {
				Logger.Info("No palette file found at {0}.", Path.Combine(_altcolorPath, gameName));
				return null;
			}

			try {
				loader.Load(vniKey);
				return new VniColorizer(loader.Pal, loader.Animations) { ScalerMode = scalerMode };

			} catch (Exception e) {
				Logger.Warn(e, "Error initializing colorizer: {0}", e.Message);
				return null;
			}
		}

		public AbstractConverter LoadPlugin(PluginConfig[] pluginConfigs, bool colorize, string gameName, Color defaultColor, Color[] palette)
		{
			if (_altcolorPath == null || pluginConfigs == null) {
				return null;
			}

			if (pluginConfigs.Length == 0) {
				Logger.Info("[plugin] No colorization plugins configured.");
			}

			// grab the first configured plugin that is active or has passthrough enabled.
			foreach (var config in pluginConfigs) {
				var plugin = new ColorizationPlugin(config, colorize, _altcolorPath, gameName, defaultColor, palette);
				var passthrough = config.PassthroughEnabled && plugin.IsAvailable;
				if (!plugin.CanColorize && !passthrough) {
					continue;
				}

				Logger.Info($"[plugin] Plugin {plugin.GetName()} v{plugin.GetVersion()} loaded.");
				Analytics.Instance.SetColorizer($"PLUGIN ({Path.GetFileName(config.Path)})");

				return plugin;
			}
			return null;
		}
	}
}

