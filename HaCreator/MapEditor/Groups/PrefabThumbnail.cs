using HaCreator.MapEditor.Instance;
using HaCreator.MapEditor.Instance.Shapes;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace HaCreator.MapEditor
{
    internal static class PrefabThumbnail
    {
        internal static string Render(BoardItem[] items, FootholdLine[] lines)
        {
            // Use the same frame-zero sprite images and origins as Board.RegenerateMinimap.
            int left = items.Min(i => i.Left), top = items.Min(i => i.Top);
            float scale = Math.Min(144f / Math.Max(1, items.Max(i => i.Right) - left),
                                   96f / Math.Max(1, items.Max(i => i.Bottom) - top));
            using var bitmap = new Bitmap(160, 112);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.FromArgb(39, 47, 59));
                graphics.TranslateTransform(80 - (items.Max(i => i.Right) - left) * scale / 2,
                    56 - (items.Max(i => i.Bottom) - top) * scale / 2);
                graphics.ScaleTransform(scale, scale);
                foreach (var item in items.OrderBy(i => (i as IContainsLayerInfo)?.LayerNumber ?? int.MaxValue).ThenBy(i => i.Z))
                {
                    if (item.Image is not Bitmap image) continue;
                    var rect = new Rectangle(item.Left - left, item.Top - top, image.Width, image.Height);
                    if (item is IFlippable { Flip: true })
                        graphics.DrawImage(image, rect, image.Width, 0, -image.Width, image.Height, GraphicsUnit.Pixel);
                    else graphics.DrawImage(image, rect);
                }
                using var pen = new Pen(Color.Aquamarine, 1.5f / scale);
                foreach (var line in lines)
                    graphics.DrawLine(pen, line.FirstDot.X - left, line.FirstDot.Y - top, line.SecondDot.X - left, line.SecondDot.Y - top);
                foreach (var dot in items.OfType<MapleDot>())
                    graphics.FillEllipse(Brushes.White, dot.X - left - 2 / scale, dot.Y - top - 2 / scale, 4 / scale, 4 / scale);
            }
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            return Convert.ToBase64String(stream.ToArray());
        }
    }
}
