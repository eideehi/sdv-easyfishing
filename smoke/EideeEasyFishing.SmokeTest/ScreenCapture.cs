using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>The result of one screenshot request.</summary>
    internal sealed class CaptureOutcome
    {
        public string Path { get; set; }
        public bool Captured { get; set; }
        public string Detail { get; set; } = "";
    }

    /// <summary>
    /// Takes screenshots while the window is minimized. The backbuffer is black then, so a
    /// postfix on the game's final screen composition draws the world and UI render targets a
    /// second time into an off-screen target, reads it back and writes a PNG. The game is made
    /// to render through those targets even at zoom 1. Installed only for smoke runs.
    /// </summary>
    internal static class ScreenCapture
    {
        private const int FadeTimeoutMs = 15000;
        private const int CaptureTimeoutMs = 5000;

        private static string _pendingPath;
        private static CaptureOutcome _pendingOutcome;
        private static Func<bool> _pendingFrameCondition;
        private static int _rejectedFrames;
        private static bool _splitFrameReady;
        private static RenderTarget2D _target;

        public static string InstallError { get; private set; } = "not installed";

        public static void Install(Harmony harmony)
        {
            try
            {
                var onBuffer = AccessTools.Method(typeof(Game1), nameof(Game1.ShouldDrawOnBuffer));
                var render = AccessTools.Method(typeof(Game1), "renderScreenBuffer", new[] { typeof(RenderTarget2D) });
                if (onBuffer == null || render == null)
                {
                    InstallError = $"missing member StardewValley.Game1.{(onBuffer == null ? "ShouldDrawOnBuffer()" : "renderScreenBuffer(RenderTarget2D)")}";
                    return;
                }
                harmony.Patch(onBuffer, postfix: new HarmonyMethod(typeof(ScreenCapture), nameof(DrawOnBufferPostfix)));
                harmony.Patch(render, postfix: new HarmonyMethod(typeof(ScreenCapture), nameof(RenderScreenBufferPostfix)));
                InstallError = null;
            }
            catch (Exception ex)
            {
                InstallError = $"screenshot capture could not be installed: {ex.GetType().Name}: {ex.Message}";
            }
        }

        /// <summary>
        /// Waits until no fade covers the screen, then captures into
        /// <c>&lt;directory&gt;/&lt;name&gt;.png</c> the first frame on which no fade covers the
        /// screen and the given condition holds. Frames that do not qualify are passed over.
        /// </summary>
        public static IEnumerable<object> Capture(string directory, string name, CaptureOutcome outcome, Func<bool> frameCondition = null)
        {
            outcome.Path = Path.Combine(directory, name + ".png");
            if (InstallError != null)
            {
                outcome.Detail = InstallError;
                yield break;
            }

            var wait = new WaitResult();
            foreach (object step in Wait.Until(() => !IsFading(), FadeTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                outcome.Detail = $"{wait.Describe("the screen fade to finish", FadeTimeoutMs)} (globalFade={Game1.globalFade} fadeToBlack={Game1.fadeToBlack} alpha={Game1.fadeToBlackAlpha:F2})";
                yield break;
            }

            _rejectedFrames = 0;
            _pendingFrameCondition = frameCondition;
            _pendingOutcome = outcome;
            _pendingPath = outcome.Path;
            foreach (object step in Wait.Until(() => _pendingPath == null, CaptureTimeoutMs, wait)) yield return step;
            if (!wait.Met)
            {
                _pendingPath = null;
                _pendingOutcome = null;
                _pendingFrameCondition = null;
                outcome.Detail = $"no qualifying frame was drawn within {CaptureTimeoutMs}ms ({_rejectedFrames} frame(s) passed over because a fade covered the screen or the scene condition did not hold)";
            }
        }

        private static bool IsFading()
        {
            return Game1.globalFade || (Game1.fadeToBlack && Game1.fadeToBlackAlpha > 0f);
        }

        private static void DrawOnBufferPostfix(ref bool __result)
        {
            __result = true;
        }

        private static void RenderScreenBufferPostfix(RenderTarget2D target_screen)
        {
            string path = _pendingPath;
            CaptureOutcome outcome = _pendingOutcome;
            if (path == null || outcome == null) return;
            bool split = LocalMultiplayer.IsLocalMultiplayer();
            try
            {
                bool ready = !IsFading() && (_pendingFrameCondition == null || _pendingFrameCondition());
                if (split)
                {
                    // Each view must qualify on this frame. Only the last one can read both.
                    var instances = GameRunner.instance.gameInstances;
                    if (Game1.game1 == instances[0]) _splitFrameReady = true;
                    _splitFrameReady &= ready && Game1.game1.screen != null && Game1.game1.uiScreen != null;
                    if (Game1.game1 != instances[^1]) return;
                    ready = _splitFrameReady;
                    _splitFrameReady = false;
                }
                if (!ready)
                {
                    _rejectedFrames++;
                    return;
                }
            }
            catch
            {
                _splitFrameReady = false;
                _rejectedFrames++;
                return;
            }
            _pendingPath = null;
            _pendingOutcome = null;
            _pendingFrameCondition = null;

            var timer = Stopwatch.StartNew();
            try
            {
                GraphicsDevice device = Game1.graphics.GraphicsDevice;
                int width = device.PresentationParameters.BackBufferWidth;
                int height = device.PresentationParameters.BackBufferHeight;
                if (width <= 0 || height <= 0)
                {
                    outcome.Detail = $"the backbuffer is empty ({width}x{height})";
                    return;
                }

                // Compose the frame the same way the game's screen composition does, but into an
                // off-screen target that can be read back while the window is minimized.
                if (_target == null || _target.Width != width || _target.Height != height)
                {
                    _target?.Dispose();
                    _target = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
                }
                // Keep a failed capture from leaving the game's sprite batch open.
                using var batch = new SpriteBatch(device);
                device.SetRenderTarget(_target);
                try
                {
                    device.Clear(Game1.bgColor);
                    if (split)
                    {
                        // Mirror Game1.DrawSplitScreenWindow into our readable target.
                        foreach (Game1 instance in GameRunner.instance.gameInstances)
                        {
                            var origin = new Vector2(instance.localMultiplayerWindow.X, instance.localMultiplayerWindow.Y);
                            DrawLayer(instance.screen, origin, instance.instanceOptions.zoomLevel, BlendState.AlphaBlend);
                            DrawLayer(instance.uiScreen, origin, instance.instanceOptions.uiScale, BlendState.AlphaBlend);
                        }
                    }
                    else
                    {
                        DrawLayer(target_screen, Vector2.Zero, Game1.options.zoomLevel, BlendState.Opaque);
                        DrawLayer(Game1.game1.uiScreen, Vector2.Zero, Game1.options.uiScale, BlendState.AlphaBlend);
                    }
                }
                finally
                {
                    device.SetRenderTarget(null);
                }

                void DrawLayer(RenderTarget2D layer, Vector2 origin, float scale, BlendState blend)
                {
                    if (layer == null) return;
                    batch.Begin(SpriteSortMode.Deferred, blend, SamplerState.LinearClamp, DepthStencilState.Default, RasterizerState.CullNone);
                    batch.Draw(layer, origin, layer.Bounds, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 1f);
                    batch.End();
                }

                var pixels = new Color[width * height];
                _target.GetData(pixels);
                bool nonBlank = true;
                string stats = "";
                foreach (Game1 instance in GameRunner.instance.gameInstances)
                {
                    Rectangle area = split ? instance.localMultiplayerWindow : _target.Bounds;
                    nonBlank &= IsNonBlank(pixels, width, area, out string viewStats);
                    stats = Text.Join(stats, $"screen {instance.instanceIndex}: {viewStats}");
                }
                PngWriter.Write(path, pixels, width, height);

                outcome.Captured = nonBlank;
                outcome.Detail = $"{width}x{height} {stats} nonBlank={nonBlank} bytes={new FileInfo(path).Length} ms={timer.ElapsedMilliseconds}";
            }
            catch (Exception ex)
            {
                outcome.Detail = $"capture failed: {ex.GetType().Name}: {ex.Message}";
            }
        }

        /// <summary>A frame counts as non-blank when its luminance varies and it holds more than a few colors.</summary>
        private static bool IsNonBlank(Color[] pixels, int width, Rectangle area, out string stats)
        {
            if (area.Width <= 0 || area.Height <= 0 || area.Left < 0 || area.Right > width ||
                area.Top < 0 || area.Bottom > pixels.Length / width)
            {
                stats = $"invalid view bounds {area}";
                return false;
            }
            double sum = 0, sumSquares = 0;
            int count = 0;
            var colors = new HashSet<int>();
            int size = area.Width * area.Height;
            int step = Math.Max(1, size / 40000);
            for (int i = 0; i < size; i += step)
            {
                Color color = pixels[(area.Y + i / area.Width) * width + area.X + i % area.Width];
                double luminance = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
                sum += luminance;
                sumSquares += luminance * luminance;
                count++;
                if (colors.Count < 5000)
                {
                    colors.Add(((color.R >> 3) << 10) | ((color.G >> 3) << 5) | (color.B >> 3));
                }
            }
            double mean = sum / count;
            double deviation = Math.Sqrt(Math.Max(0, sumSquares / count - mean * mean));
            stats = $"luminanceMean={mean:F1} luminanceDeviation={deviation:F1} colors={colors.Count}";
            return deviation > 5 && colors.Count > 16;
        }
    }

    /// <summary>A minimal PNG writer (8-bit RGB, no filtering), so captures need no image library.</summary>
    internal static class PngWriter
    {
        private static readonly uint[] CrcTable = BuildCrcTable();

        public static void Write(string path, Color[] pixels, int width, int height)
        {
            using FileStream file = File.Create(path);
            file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

            var header = new byte[13];
            WriteBigEndian(header, 0, (uint)width);
            WriteBigEndian(header, 4, (uint)height);
            header[8] = 8; // bit depth
            header[9] = 2; // RGB
            WriteChunk(file, "IHDR", header);

            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + width * 3];
                for (int y = 0; y < height; y++)
                {
                    int offset = 1;
                    for (int x = 0; x < width; x++)
                    {
                        Color color = pixels[y * width + x];
                        row[offset++] = color.R;
                        row[offset++] = color.G;
                        row[offset++] = color.B;
                    }
                    zlib.Write(row, 0, row.Length);
                }
            }
            WriteChunk(file, "IDAT", compressed.ToArray());
            WriteChunk(file, "IEND", Array.Empty<byte>());
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            var length = new byte[4];
            WriteBigEndian(length, 0, (uint)data.Length);
            stream.Write(length);
            byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes);
            stream.Write(data);
            uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
            var crcBytes = new byte[4];
            WriteBigEndian(crcBytes, 0, crc);
            stream.Write(crcBytes);
        }

        private static uint Crc(uint crc, byte[] data)
        {
            foreach (byte value in data)
            {
                crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
            }
            return crc;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }

        private static void WriteBigEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }
}
