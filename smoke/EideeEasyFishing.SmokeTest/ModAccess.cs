using System;
using System.Reflection;
using StardewModdingAPI;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>
    /// Reaches the loaded Eidee Easy Fishing instance without a compile-time reference, so one
    /// smoke build tests any build of the mod. Members are looked up by name; a missing member
    /// is reported with its full name so the check that needs it fails loudly.
    /// </summary>
    internal sealed class ModAccess
    {
        public const string ModId = "net.eidee.stardew_valley.easy_fishing";

        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // The mod keeps its loaded options in this field; replacing the field's object (reload,
        // config menu reset) is followed because every access reads the field again.
        private const string ConfigFieldName = "_config";

        private readonly object _mod;

        private ModAccess(object mod)
        {
            _mod = mod;
        }

        /// <summary>The mod's entry class name, for messages.</summary>
        public string TypeName => _mod.GetType().FullName;

        /// <summary>The mod's own translations, so expected texts come from the deployed i18n files.</summary>
        public ITranslationHelper Translation => (_mod as IMod)?.Helper?.Translation;

        /// <summary>
        /// Finds the mod instance through SMAPI's mod registry: the registry entry exposes the
        /// loaded instance through its <c>Mod</c> property.
        /// </summary>
        public static ModAccess Find(IModHelper helper, out string error)
        {
            error = null;
            IModInfo info = helper.ModRegistry.Get(ModId);
            if (info == null)
            {
                error = $"the mod {ModId} is not loaded";
                return null;
            }

            PropertyInfo modProperty = info.GetType().GetProperty("Mod", InstanceMembers);
            if (modProperty == null)
            {
                error = $"missing member {info.GetType().FullName}.Mod";
                return null;
            }

            object mod = modProperty.GetValue(info);
            if (mod == null)
            {
                error = $"{info.GetType().FullName}.Mod is null for {ModId}";
                return null;
            }
            return new ModAccess(mod);
        }

        /// <summary>Read the current screen's rod, or the field used before split-screen isolation.</summary>
        public bool TryGetAutoRecastRod(out object rod, out string error)
        {
            var property = _mod.GetType().GetProperty("AutoRecastRod", InstanceMembers);
            if (property == null) return TryGetField("_autoRecastRod", out rod, out error);
            rod = property.GetValue(_mod);
            error = null;
            return true;
        }

        /// <summary>Reads a field of the mod's entry class.</summary>
        public bool TryGetField(string name, out object value, out string error)
        {
            value = null;
            FieldInfo field = _mod.GetType().GetField(name, InstanceMembers);
            if (field == null)
            {
                error = $"missing member {TypeName}.{name}";
                return false;
            }
            value = field.GetValue(_mod);
            error = null;
            return true;
        }

        /// <summary>Reads one of the mod's loaded options.</summary>
        public bool TryGetConfig(string name, out object value, out string error)
        {
            value = null;
            if (!TryGetConfigProperty(name, out object config, out PropertyInfo property, out error)) return false;
            value = property.GetValue(config);
            return true;
        }

        /// <summary>
        /// Sets one of the mod's loaded options in memory (the config file is never written) and
        /// registers the undo step that puts the previous value back and reads it again.
        /// </summary>
        public bool TrySetConfig(string name, object value, CleanupList cleanup, out string error)
        {
            if (!TryGetConfigProperty(name, out object config, out PropertyInfo property, out error)) return false;

            object previous = property.GetValue(config);
            property.SetValue(config, Convert.ChangeType(value, property.PropertyType));
            cleanup.Add($"config {name}={previous}", () =>
            {
                if (!TryGetConfigProperty(name, out object current, out PropertyInfo currentProperty, out string restoreError)) return restoreError;
                currentProperty.SetValue(current, previous);
                object after = currentProperty.GetValue(current);
                return Equals(after, previous) ? null : $"reads {after} after the restore";
            });
            return true;
        }

        private bool TryGetConfigProperty(string name, out object config, out PropertyInfo property, out string error)
        {
            property = null;
            if (!TryGetField(ConfigFieldName, out config, out error)) return false;
            if (config == null)
            {
                error = $"{TypeName}.{ConfigFieldName} is null";
                return false;
            }

            property = config.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property == null || !property.CanRead || !property.CanWrite)
            {
                error = $"missing member {config.GetType().FullName}.{name}";
                return false;
            }
            return true;
        }
    }
}
