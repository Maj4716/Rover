using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace RoverPet
{
    internal sealed class Clip
    {
        public readonly int First;
        public readonly int Count;
        public readonly int FrameDelay;
        public readonly int HoldFirst;
        public readonly int HoldLast;
        public readonly int HoldRepeat;
        private readonly int extraFrames;

        public Clip(int first, int count, int frameDelay, int holdFirst = 0, int holdLast = 0, int holdRepeat = 1)
        {
            First = first;
            Count = count;
            FrameDelay = frameDelay;
            HoldFirst = holdFirst;
            HoldLast = holdLast;
            HoldRepeat = holdRepeat;
            if (holdFirst >= 0 && holdLast >= holdFirst && holdLast < count && holdRepeat > 1)
                extraFrames = (holdLast - holdFirst + 1) * (holdRepeat - 1);
        }

        public int PlaybackCount { get { return Count + extraFrames; } }
        public int Duration { get { return PlaybackCount * FrameDelay; } }

        public int FrameAt(int sample)
        {
            if (extraFrames == 0 || sample < HoldFirst)
                return sample;
            if (sample <= HoldLast + extraFrames)
                return HoldFirst + (sample - HoldFirst) % (HoldLast - HoldFirst + 1);
            return sample - extraFrames;
        }
    }

    internal struct DepthFrame
    {
        public readonly double Scale;
        public readonly double X;
        public readonly double Y;
        public readonly byte Opacity;

        public DepthFrame(double scale, double x, double y, byte opacity)
        {
            Scale = scale;
            X = x;
            Y = y;
            Opacity = opacity;
        }
    }

    internal sealed class Artwork : IDisposable
    {
        private sealed class Frame
        {
            public readonly Rectangle Source;
            public readonly Point Offset;
            public readonly int[] Bottom;
            public readonly DepthFrame? Depth;

            public Frame(string[] entry)
            {
                Source = new Rectangle(Number(entry[1]), Number(entry[2]), Number(entry[3]), Number(entry[4]));
                Offset = new Point(Number(entry[5]), Number(entry[6]));
                Bottom = new[] { Number(entry[7]), Number(entry[8]) };
                if (entry.Length >= 13)
                    Depth = new DepthFrame(Number(entry[9]) / 10000.0, Number(entry[10]) / 10000.0,
                        Number(entry[11]) / 10000.0, (byte)Number(entry[12]));
            }
        }

        private readonly Dictionary<string, Clip> clips = new Dictionary<string, Clip>(StringComparer.Ordinal);
        private readonly ImageAttributes sampling = new ImageAttributes();
        private readonly Frame[] frames;
        private readonly byte[][][] eyeMasks;
        private readonly PointF[] eyeAnchors;
        private Bitmap atlas;
        private Bitmap eyeLayer;
        private Bitmap reducedLayer;
        private int scale;
        public readonly Size SpriteSize;
        public readonly Icon Icon;
        internal readonly PointF NeutralGaze;
        internal readonly int WalkTravel;
        private readonly float? depthGround;
        private const double PupilRadius = .535;
        private const double PupilTravel = .399;

        public Artwork(bool retro)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var entries = new List<Frame>();
            PointF eyeAnchor;
            using (var csv = new StreamReader(assembly.GetManifestResourceStream("rover.frames")))
            {
                string[] size = csv.ReadLine().Split(',');
                SpriteSize = new Size(Number(size[0]), Number(size[1]));
                eyeAnchor = new PointF(float.Parse(size[3], CultureInfo.InvariantCulture), float.Parse(size[4], CultureInfo.InvariantCulture));
                NeutralGaze = size.Length >= 7
                    ? new PointF(float.Parse(size[5], CultureInfo.InvariantCulture), float.Parse(size[6], CultureInfo.InvariantCulture))
                    : new PointF(.054f, .176f);
                if (size.Length >= 9)
                    depthGround = Number(size[8]);
                for (string line = csv.ReadLine(); line != null; line = csv.ReadLine())
                {
                    string[] entry = line.Split(',');
                    if (entry[0] == "@frame")
                        entries.Add(new Frame(entry));
                    else
                        clips.Add(entry[0], entry.Length >= 7
                            ? new Clip(Number(entry[1]), Number(entry[2]), Number(entry[3]), Number(entry[4]), Number(entry[5]), Number(entry[6]))
                            : new Clip(Number(entry[1]), Number(entry[2]), Number(entry[3])));
                }
                WalkTravel = size.Length >= 8 ? Number(size[7]) : (int)Math.Round(SpriteSize.Width * .39 * clips["Walk"].Duration / 1000);
            }
            frames = entries.ToArray();
            eyeMasks = new[] { new byte[frames.Length][], new byte[frames.Length][] };
            using (var eyes = new BinaryReader(assembly.GetManifestResourceStream("rover.eyes")))
            {
                foreach (byte[][] masks in eyeMasks)
                    for (int index = 0; index < masks.Length; index++)
                        masks[index] = eyes.ReadBytes(eyes.ReadUInt16() * 6);
            }
            eyeAnchors = new PointF[frames.Length];
            for (int frame = 0; frame < frames.Length; frame++)
                eyeAnchors[frame] = MeasureEyes(eyeMasks[1][frame], eyeAnchor);
            UseStableAnchor("Blink", "Idle");
            UseStableAnchor("Wink", "Idle");
            UseStableAnchor("RestBlink", "Rest");
            using (var icon = assembly.GetManifestResourceStream("rover.icon"))
            using (var loaded = new Icon(icon))
            {
                Icon = (Icon)loaded.Clone();
            }
            sampling.SetWrapMode(WrapMode.TileFlipXY);
            SetPixelMode(retro);
        }

        private static PointF MeasureEyes(byte[] mask, PointF fallback)
        {
            var x = new int[2];
            var y = new int[2];
            var count = new int[2];
            for (int index = 0; index < mask.Length; index += 6)
            {
                if (mask[index + 4] < 128)
                    continue;
                int side = mask[index + 5];
                x[side] += mask[index];
                y[side] += mask[index + 1];
                count[side]++;
            }
            if (count[0] == 0 || count[1] == 0)
                return fallback;
            return new PointF((x[0] / (float)count[0] + x[1] / (float)count[1] + 1) / 4,
                              (y[0] / (float)count[0] + y[1] / (float)count[1] + 1) / 4);
        }

        private void UseStableAnchor(string moving, string pose)
        {
            Clip clip = clips[moving];
            PointF anchor = eyeAnchors[clips[pose].First];
            for (int index = clip.First; index < clip.First + clip.Count; index++)
                eyeAnchors[index] = anchor;
        }

        public void SetPixelMode(bool retro)
        {
            int newScale = retro ? 1 : 2;
            if (newScale == scale)
                return;
            Bitmap next;
            using (var png = Assembly.GetExecutingAssembly().GetManifestResourceStream(retro ? "rover.retro" : "rover.sprites"))
            using (var image = new Bitmap(png))
                next = image.Clone(new Rectangle(Point.Empty, image.Size), PixelFormat.Format32bppPArgb);
            if (atlas != null) atlas.Dispose();
            if (eyeLayer != null) eyeLayer.Dispose();
            atlas = next;
            eyeLayer = null;
            scale = newScale;
        }

        private static int Number(string value)
        {
            return int.Parse(value, CultureInfo.InvariantCulture);
        }

        public Clip GetClip(string name)
        {
            return clips[name];
        }

        public bool HasClip(string name) { return clips.ContainsKey(name); }
        public DepthFrame? DepthAt(int frame) { return frames[frame].Depth; }
        public float DepthGround { get { return depthGround ?? GroundY; } }

        private Rectangle Scaled(Rectangle source)
        {
            return new Rectangle(source.X * scale, source.Y * scale, source.Width * scale, source.Height * scale);
        }

        public float GroundY { get { return frames[clips["Idle"].First].Bottom[scale - 1] / (float)scale; } }
        public bool HasLiveEyes(int frame) { return eyeMasks[scale - 1][frame].Length != 0; }

        public int VisibleBottom(int frame, Rectangle target)
        {
            return target.Top + (int)Math.Ceiling((double)frames[frame].Bottom[scale - 1] * target.Height / (scale * SpriteSize.Height));
        }

        public PointF GazeAt(int frame, Point cursor, Rectangle target, bool flipped)
        {
            PointF eyeAnchor = eyeAnchors[frame];
            float anchor = eyeAnchor.X / SpriteSize.Width;
            float dx = ((cursor.X - target.Left) / (float)target.Width - (flipped ? 1 - anchor : anchor)) / .66f;
            float dy = ((cursor.Y - target.Top) / (float)target.Height - eyeAnchor.Y / SpriteSize.Height) / .55f;
            return GazeAt(flipped ? -dx : dx, dy);
        }

        public PointF GazeAt(double horizontal, double vertical)
        {
            double xLimit = horizontal < 0 ? -.456 : .564;
            double yLimit = vertical > 0 ? -.334 : .626;
            return new PointF((float)(NeutralGaze.X + (xLimit - NeutralGaze.X) * Math.Min(1, Math.Abs(horizontal))),
                              (float)(NeutralGaze.Y + (yLimit - NeutralGaze.Y) * Math.Min(1, Math.Abs(vertical))));
        }

        public void Draw(Graphics graphics, int frame, Rectangle target, bool facingRight, PointF gaze)
        {
            DrawSprite(graphics, frame, target, facingRight, gaze, false);
        }

        private void DrawSprite(Graphics graphics, int frame, Rectangle target, bool facingRight, PointF gaze, bool reducing)
        {
            Frame placement = frames[frame];
            Rectangle source = Scaled(placement.Source);
            Bitmap bitmap = atlas;
            byte[] mask = eyeMasks[scale - 1][frame];
            if (mask.Length != 0)
            {
                var cell = new Rectangle(placement.Offset.X * scale, placement.Offset.Y * scale, source.Width, source.Height);
                DrawEyes(source, cell, mask, gaze);
                bitmap = eyeLayer;
                source = cell;
            }
            float zoomX = target.Width / (float)SpriteSize.Width;
            float zoomY = target.Height / (float)SpriteSize.Height;
            float start = placement.Offset.X * zoomX;
            float end = (placement.Offset.X + placement.Source.Width) * zoomX;
            float left = facingRight ? target.Right - start : target.Left + start;
            float right = facingRight ? target.Right - end : target.Left + end;
            float top = target.Top + placement.Offset.Y * zoomY;
            float bottom = top + placement.Source.Height * zoomY;
            var points = new[] { new PointF(left, top), new PointF(right, top), new PointF(left, bottom) };
            if (reducing)
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            else
                graphics.InterpolationMode = scale == 1 || (zoomX == scale && zoomY == scale)
                    ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(bitmap, points, source, GraphicsUnit.Pixel, sampling);
        }

        public void DrawReduced(Graphics graphics, int frame, Rectangle target, bool facingRight, PointF gaze, int block)
        {
            if (block == 1)
            {
                DrawSprite(graphics, frame, target, facingRight, gaze, true);
                return;
            }
            var logical = new Rectangle(0, 0, target.Width / block, target.Height / block);
            if (reducedLayer == null)
                reducedLayer = new Bitmap(SpriteSize.Width, SpriteSize.Height, PixelFormat.Format32bppPArgb);
            using (Graphics layer = Graphics.FromImage(reducedLayer))
            {
                layer.Clear(Color.Transparent);
                DrawSprite(layer, frame, logical, facingRight, gaze, true);
            }
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(reducedLayer, target, logical, GraphicsUnit.Pixel);
        }

        private void DrawEyes(Rectangle source, Rectangle cell, byte[] mask, PointF gaze)
        {
            if (eyeLayer == null)
                eyeLayer = new Bitmap(SpriteSize.Width * scale, SpriteSize.Height * scale, PixelFormat.Format32bppPArgb);
            using (Graphics layer = Graphics.FromImage(eyeLayer))
            {
                layer.Clear(Color.Transparent);
                layer.CompositingMode = CompositingMode.SourceCopy;
                layer.InterpolationMode = InterpolationMode.NearestNeighbor;
                layer.PixelOffsetMode = PixelOffsetMode.Half;
                layer.DrawImage(atlas, cell, source, GraphicsUnit.Pixel);
            }

            // The rasterizer exports eye coordinates only at pixels visible through the eyelids.
            BitmapData data = eyeLayer.LockBits(new Rectangle(Point.Empty, eyeLayer.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                PointF left = PupilCenter(gaze, -1), right = PupilCenter(gaze, 1);
                for (int index = 0; index < mask.Length; index += 6)
                {
                    PointF center = mask[index + 5] == 0 ? left : right;
                    double x = (mask[index + 2] - 128) / 112.0 - center.X;
                    double y = (mask[index + 3] - 128) / 112.0 - center.Y;
                    double pupil = (x * x + y * y) / (PupilRadius * PupilRadius);
                    double ink = Clamp((1.12 - pupil) * 6.4, 0, 1) * (mask[index + 4] / 255.0);
                    if (ink < .01)
                        continue;
                    double glint = scale == 1 ? 0 : Clamp(1.05 - Square((x + .130) / .154) - Square((y - .131) / .122), 0, 1);
                    IntPtr pixel = IntPtr.Add(data.Scan0, mask[index + 1] * data.Stride + mask[index] * 4);
                    double alpha = Marshal.ReadByte(pixel, 3) / 255.0;
                    Ink(pixel, 0, 5 + 198 * glint, ink, alpha);
                    Ink(pixel, 1, 8 + 204 * glint, ink, alpha);
                    Ink(pixel, 2, 10 + 204 * glint, ink, alpha);
                }
            }
            finally { eyeLayer.UnlockBits(data); }
        }

        internal static PointF PupilCenter(PointF gaze, int side)
        {
            // Keep this in sync with the baked poses in source/art/gaze.py.
            double down = Math.Max(0, -.198 - gaze.Y);
            double direction = Clamp(gaze.X / .20, -1, 1);
            double x = gaze.X + .86 * direction * down - side * .099;
            double y = gaze.Y + .47 * down - side * .038;

            double inward = Clamp(-side * x / PupilTravel, 0, 1);
            double vertical = y < 0 ? .350 - .080 * inward : PupilTravel;
            double scale = Math.Max(1, Math.Sqrt(Square(x / PupilTravel) + Square(y / vertical)));
            return new PointF((float)(x / scale), (float)(y / scale));
        }

        private static void Ink(IntPtr pixel, int channel, double color, double weight, double alpha)
        {
            int old = Marshal.ReadByte(pixel, channel);
            Marshal.WriteByte(pixel, channel, (byte)Math.Round(old + (color * alpha - old) * weight));
        }

        private static double Clamp(double value, double low, double high)
        {
            return Math.Max(low, Math.Min(high, value));
        }

        private static double Square(double value) { return value * value; }

        public void Dispose()
        {
            Icon.Dispose();
            atlas.Dispose();
            if (eyeLayer != null) eyeLayer.Dispose();
            if (reducedLayer != null) reducedLayer.Dispose();
            sampling.Dispose();
        }
    }
}
