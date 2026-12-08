using System;
using System.Runtime.InteropServices;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>Minimizes and inspects the game's own window through SDL, which MonoGame DesktopGL uses.</summary>
    internal static class WindowControl
    {
        public const string Minimized = "minimized";
        public const string NotMinimized = "not-minimized";
        public const string Unknown = "unknown";

        private const uint SdlWindowMinimized = 0x40;
        private const uint SdlWindowInputFocus = 0x200;

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void SDL_MinimizeWindow(IntPtr window);

        [DllImport("SDL2.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint SDL_GetWindowFlags(IntPtr window);

        /// <summary>Asks SDL to minimize the game window. Returns an error message, or null on success.</summary>
        public static string TryMinimize()
        {
            try
            {
                if (!TryGetHandle(out IntPtr handle)) return "the game window does not exist yet";
                SDL_MinimizeWindow(handle);
                return null;
            }
            catch (Exception ex)
            {
                return $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        public static bool IsMinimized()
        {
            return TryGetFlags(out uint flags, out _) && (flags & SdlWindowMinimized) != 0;
        }

        /// <summary>Whether SDL reports that the game window has input focus.</summary>
        public static bool HasInputFocus()
        {
            return TryGetFlags(out uint flags, out _) && (flags & SdlWindowInputFocus) != 0;
        }

        /// <summary>The compact window state recorded in the summary at each check start.</summary>
        public static string State()
        {
            if (!TryGetFlags(out uint flags, out _)) return Unknown;
            return (flags & SdlWindowMinimized) != 0 ? Minimized : NotMinimized;
        }

        /// <summary>A detailed window description for log messages.</summary>
        public static string Describe()
        {
            if (!TryGetFlags(out uint flags, out string error)) return $"window={Unknown} ({error})";
            bool active = Game1.game1?.IsActive ?? false;
            return $"window={((flags & SdlWindowMinimized) != 0 ? Minimized : NotMinimized)} inputFocus={(flags & SdlWindowInputFocus) != 0} isActive={active}";
        }

        private static bool TryGetHandle(out IntPtr handle)
        {
            handle = GameRunner.instance?.Window?.Handle ?? IntPtr.Zero;
            return handle != IntPtr.Zero;
        }

        private static bool TryGetFlags(out uint flags, out string error)
        {
            flags = 0;
            error = null;
            try
            {
                if (!TryGetHandle(out IntPtr handle))
                {
                    error = "the game window does not exist yet";
                    return false;
                }
                flags = SDL_GetWindowFlags(handle);
                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }
    }
}
