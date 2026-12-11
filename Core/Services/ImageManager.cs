using EverLoader.Models;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace EverLoader.Services
{
    /// <summary>
    /// Cross-platform port of the original System.Drawing based ImageManager (uses SkiaSharp).
    /// </summary>
    public class ImageManager
    {
        private static readonly HttpClient _http = CreateClient();
        private readonly UserSettingsManager _userSettingsManager;

        public ImageManager(UserSettingsManager userSettingsManager)
        {
            _userSettingsManager = userSettingsManager;
        }

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.DefaultRequestHeaders.UserAgent.ParseAdd("EverLoader-macOS");
            return c;
        }

        /// <summary>
        /// Resizes a source image and stores into target image paths
        /// </summary>
        /// <param name="sourceImagePath">Path or URL to a jpg, png, gif, bmp or webp</param>
        public async Task ResizeImage(string sourceImagePath, GameInfo game, IEnumerable<ImageInfo> targets, bool saveOriginal = true)
        {
            byte[] fileBytes = sourceImagePath.StartsWith("http")
                ? await _http.GetByteArrayAsync(sourceImagePath)
                : await File.ReadAllBytesAsync(sourceImagePath);

            await Task.Run(() => ResizeImage(fileBytes, game, targets, saveOriginal: saveOriginal));
        }

        public void ResizeImage(byte[] fileBytes, GameInfo game, IEnumerable<ImageInfo> targets, bool saveOriginal = true)
        {
            var optimize = _userSettingsManager.UserSettings.OptimizeImageSizes;
            using (var source = Decode(fileBytes))
            {
                foreach (var target in targets)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target.LocalPath));
                    if (saveOriginal)
                    {
                        //save source image as PNG in source folder
                        var origImagePath = GamesManager.GetSourceImagePath(target.LocalPath);
                        Directory.CreateDirectory(Path.GetDirectoryName(origImagePath));
                        SavePng(source, origImagePath, optimize: false);
                    }

                    // if target is landscape (i.e. banner) => use smart cropping
                    // if difference between source and target image aspect ratio is less than 15% => use smart cropping
                    // else => resize with padding
                    double sourceAspectRatio = (double)source.Width / source.Height;
                    double targetAspectRatio = (double)target.Size.Width / target.Size.Height;
                    bool useSmartCropping = targetAspectRatio > 1 || Math.Abs((sourceAspectRatio - targetAspectRatio) / sourceAspectRatio) <= .15;

                    SKBitmap targetImg;
                    if (useSmartCropping)
                    {
                        int cropW, cropH, offX, offY;
                        if (sourceAspectRatio > targetAspectRatio)
                        {
                            // source image is relatively wider than target: remove parts of left and right side
                            cropH = source.Height;
                            cropW = source.Height * target.Size.Width / target.Size.Height;
                            offX = (source.Width - cropW) / 2;
                            offY = 0;
                        }
                        else
                        {
                            // source image is relatively taller than target
                            cropW = source.Width;
                            cropH = source.Width * target.Size.Height / target.Size.Width;
                            offX = 0;
                            offY = (source.Height - cropH) / 2; //default for Middle
                            if (target.VerticalOffset != 0)
                            {
                                offY = (source.Height - cropH) * (ImageInfo.MaxVerticalOffset + target.VerticalOffset) / (2 * ImageInfo.MaxVerticalOffset);
                            }
                        }
                        cropW = Math.Clamp(cropW, 1, source.Width);
                        cropH = Math.Clamp(cropH, 1, source.Height);
                        offX = Math.Clamp(offX, 0, source.Width - cropW);
                        offY = Math.Clamp(offY, 0, source.Height - cropH);
                        targetImg = Render(source, SKRectI.Create(offX, offY, cropW, cropH), target.Size.Width, target.Size.Height,
                            SKRect.Create(0, 0, target.Size.Width, target.Size.Height));
                    }
                    else
                    {
                        targetImg = RenderPadded(source, target.Size.Width, target.Size.Height);
                    }

                    using (targetImg) SavePng(targetImg, target.LocalPath, optimize);
                }
            }

            //now refresh gameInfo
            foreach (var gameImage in targets)
            {
                switch (gameImage.ImageType)
                {
                    case ImageType.Small: game.Image = gameImage.LocalPath; break;
                    case ImageType.Medium: game.ImageHD = gameImage.LocalPath; break;
                    case ImageType.Large: game.Image1080 = gameImage.LocalPath; break;
                    case ImageType.Banner:
                        game.ImageBanner = gameImage.LocalPath;
                        game.ImageBannerVerticalOffset = gameImage.VerticalOffset;
                        break;
                }
            }
            ImagesUpdated?.Invoke(game);
        }

        /// <summary>Raised (on a background thread) after a game's artwork files were written.</summary>
        public event Action<GameInfo> ImagesUpdated;

        private static SKBitmap Decode(byte[] bytes)
        {
            var bmp = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("Unsupported or damaged image file");
            if (bmp.ColorType == SKColorType.Rgba8888 && bmp.AlphaType == SKAlphaType.Premul) return bmp;
            var converted = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(converted)) { c.Clear(SKColors.Transparent); c.DrawBitmap(bmp, 0, 0); }
            bmp.Dispose();
            return converted;
        }

        private static SKBitmap Render(SKBitmap source, SKRectI srcRect, int width, int height, SKRect destRect)
        {
            var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };

            // Enlarging a small image (e.g. a 256x224 game screenshot) with smooth filtering smears the pixel art.
            // First enlarge by a whole number with hard pixel edges, then smooth-scale only the small remainder.
            var scale = Math.Min(destRect.Width / srcRect.Width, destRect.Height / srcRect.Height);
            var k = (int)Math.Floor(scale);
            if (k >= 2)
            {
                using var crisp = new SKBitmap(new SKImageInfo(srcRect.Width * k, srcRect.Height * k, SKColorType.Rgba8888, SKAlphaType.Premul));
                using (var c = new SKCanvas(crisp))
                using (var nearest = new SKPaint { FilterQuality = SKFilterQuality.None, IsAntialias = false })
                {
                    c.Clear(SKColors.Transparent);
                    c.DrawBitmap(source, srcRect, SKRect.Create(0, 0, crisp.Width, crisp.Height), nearest);
                }
                canvas.DrawBitmap(crisp, SKRect.Create(0, 0, crisp.Width, crisp.Height), destRect, paint);
                return bmp;
            }
            // Sharp resize (Lanczos-3), close to EverLoader's high-quality bicubic. Skia's smooth filter is
            // noticeably softer, which shows on the Evercade's small box art.
            int dx = (int)Math.Round(destRect.Left), dy = (int)Math.Round(destRect.Top);
            int dw = Math.Max(1, (int)Math.Round(destRect.Width)), dh = Math.Max(1, (int)Math.Round(destRect.Height));
            using (var sharp = Lanczos(source, srcRect, dw, dh))
                canvas.DrawBitmap(sharp, dx, dy);
            return bmp;
        }

        private static double LanczosKernel(double x)
        {
            x = Math.Abs(x);
            if (x < 1e-9) return 1;
            if (x >= 3) return 0;
            var px = Math.PI * x;
            return 3 * Math.Sin(px) * Math.Sin(px / 3) / (px * px);
        }

        /// <summary>Weights for one output pixel along one axis: (first source index, weights).</summary>
        private static (int start, double[] w)[] LanczosWeights(int srcStart, int srcLen, int dstLen)
        {
            var scale = (double)srcLen / dstLen;
            var filterScale = Math.Max(scale, 1.0);
            var support = 3 * filterScale;
            var result = new (int, double[])[dstLen];
            for (int i = 0; i < dstLen; i++)
            {
                var center = (i + 0.5) * scale - 0.5;
                int first = (int)Math.Floor(center - support) + 1, last = (int)Math.Floor(center + support);
                first = Math.Max(first, 0); last = Math.Min(last, srcLen - 1);
                var w = new double[last - first + 1];
                double sum = 0;
                for (int j = first; j <= last; j++) { w[j - first] = LanczosKernel((j - center) / filterScale); sum += w[j - first]; }
                if (Math.Abs(sum) > 1e-12) for (int j = 0; j < w.Length; j++) w[j] /= sum;
                result[i] = (srcStart + first, w);
            }
            return result;
        }

        /// <summary>Resizes srcRect of source to width x height with a Lanczos-3 filter (premultiplied RGBA).</summary>
        private static SKBitmap Lanczos(SKBitmap source, SKRectI srcRect, int width, int height)
        {
            var src = source.GetPixelSpan();
            int stride = source.RowBytes, sw = srcRect.Width, sh = srcRect.Height;
            var wx = LanczosWeights(srcRect.Left, sw, width);
            var wy = LanczosWeights(srcRect.Top, sh, height);

            // horizontal pass: source rows of the rect → width columns
            var tmp = new double[width * sh * 4];
            for (int y = 0; y < sh; y++)
            {
                int row = (srcRect.Top + y) * stride;
                for (int x = 0; x < width; x++)
                {
                    var (start, w) = wx[x];
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int k = 0; k < w.Length; k++)
                    {
                        int o = row + (start + k) * 4;
                        r += src[o] * w[k]; g += src[o + 1] * w[k]; b += src[o + 2] * w[k]; a += src[o + 3] * w[k];
                    }
                    int t = (y * width + x) * 4;
                    tmp[t] = r; tmp[t + 1] = g; tmp[t + 2] = b; tmp[t + 3] = a;
                }
            }

            // vertical pass
            var dst = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
            var outPx = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                var (start, w) = wy[y];
                int first = start - srcRect.Top;
                for (int x = 0; x < width; x++)
                {
                    double r = 0, g = 0, b = 0, a = 0;
                    for (int k = 0; k < w.Length; k++)
                    {
                        int t = ((first + k) * width + x) * 4;
                        r += tmp[t] * w[k]; g += tmp[t + 1] * w[k]; b += tmp[t + 2] * w[k]; a += tmp[t + 3] * w[k];
                    }
                    var A = Math.Clamp(Math.Round(a), 0, 255);
                    int o = (y * width + x) * 4;
                    // premultiplied: colour can't exceed alpha
                    outPx[o] = (byte)Math.Clamp(Math.Round(r), 0, A);
                    outPx[o + 1] = (byte)Math.Clamp(Math.Round(g), 0, A);
                    outPx[o + 2] = (byte)Math.Clamp(Math.Round(b), 0, A);
                    outPx[o + 3] = (byte)A;
                }
            }
            // The Evercade shows the small cover enlarged, which softens it; a light sharpen after shrinking
            // keeps it crisp on the device (chosen by comparing versions on a Super Pocket).
            if (sw > width || sh > height) Sharpen(outPx, width, height, 0.7, 0.6);
            System.Runtime.InteropServices.Marshal.Copy(outPx, 0, dst.GetPixels(), outPx.Length);
            return dst;
        }

        /// <summary>Unsharp mask on premultiplied RGBA: px += amount * (px - gaussianBlur(px, sigma)).</summary>
        private static void Sharpen(byte[] px, int width, int height, double sigma, double amount)
        {
            int r = (int)Math.Ceiling(sigma * 3);
            var k = new double[2 * r + 1];
            double sum = 0;
            for (int i = -r; i <= r; i++) { k[i + r] = Math.Exp(-i * i / (2 * sigma * sigma)); sum += k[i + r]; }
            for (int i = 0; i < k.Length; i++) k[i] /= sum;

            var h = new double[px.Length];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        double v = 0;
                        for (int i = -r; i <= r; i++) v += px[(y * width + Math.Clamp(x + i, 0, width - 1)) * 4 + c] * k[i + r];
                        h[(y * width + x) * 4 + c] = v;
                    }
            var orig = (byte[])px.Clone();
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int o = (y * width + x) * 4;
                    var blurred = new double[4];
                    for (int c = 0; c < 4; c++)
                        for (int i = -r; i <= r; i++) blurred[c] += h[(Math.Clamp(y + i, 0, height - 1) * width + x) * 4 + c] * k[i + r];
                    var A = Math.Clamp(Math.Round(orig[o + 3] + amount * (orig[o + 3] - blurred[3])), 0, 255);
                    for (int c = 0; c < 3; c++)
                        px[o + c] = (byte)Math.Clamp(Math.Round(orig[o + c] + amount * (orig[o + c] - blurred[c])), 0, A);
                    px[o + 3] = (byte)A;
                }
        }

        /// <summary>Width of the original image a game's banner was made from (0 if unknown).</summary>
        public static int BannerSourceWidth(GameInfo game)
        {
            try
            {
                if (string.IsNullOrEmpty(game.ImageBanner)) return 0;
                var src = GamesManager.GetSourceImagePath(game.ImageBanner);
                if (!File.Exists(src)) return 0;
                using var codec = SKCodec.Create(src);
                return codec?.Info.Width ?? 0;
            }
            catch { return 0; }
        }

        /// <summary>Fit inside width x height keeping aspect ratio, centered on a transparent canvas.</summary>
        private static SKBitmap RenderPadded(SKBitmap source, int width, int height)
        {
            var scale = Math.Min((double)width / source.Width, (double)height / source.Height);
            var w = (float)(source.Width * scale); var h = (float)(source.Height * scale);
            return Render(source, SKRectI.Create(0, 0, source.Width, source.Height), width, height,
                SKRect.Create((width - w) / 2, (height - h) / 2, w, h));
        }

        private static void SavePng(SKBitmap bmp, string path, bool optimize)
        {
            using var pixmap = bmp.PeekPixels();
            var options = new SKPngEncoderOptions(SKPngEncoderFilterFlags.AllFilters, optimize ? 9 : 6);
            using var data = pixmap.Encode(options) ?? throw new IOException($"Could not encode {path}");
            using var fs = File.Create(path);
            data.SaveTo(fs);
        }

        /// <summary>Resize helper used by the "Create folder on MicroSD" feature.</summary>
        public static void ResizeToFile(string sourcePath, string targetPath, int width, int height, bool stretch, string canvasPath = null)
        {
            using var img = Decode(File.ReadAllBytes(sourcePath));
            using var result = stretch
                ? Render(img, SKRectI.Create(0, 0, img.Width, img.Height), width, height, SKRect.Create(0, 0, width, height))
                : RenderPadded(img, width, height);
            if (!stretch && canvasPath != null && File.Exists(canvasPath))
            {
                using var canvasBmp = Decode(File.ReadAllBytes(canvasPath));
                using (var c = new SKCanvas(canvasBmp))
                {
                    c.DrawBitmap(result, (canvasBmp.Width - result.Width) / 2f, (canvasBmp.Height - result.Height) / 2f);
                }
                SavePng(canvasBmp, targetPath, true);
            }
            else
            {
                SavePng(result, targetPath, true);
            }
        }
    }
}
