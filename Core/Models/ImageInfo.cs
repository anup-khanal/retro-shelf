namespace EverLoader.Models
{
    public struct Size
    {
        public Size(int width, int height) { Width = width; Height = height; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class ImageInfo
    {
        public const int MaxVerticalOffset = 5;

        public string LocalPath { get; set; }
        public ImageType ImageType { get; set; }
        public Size Size { get; set; }

        public int VerticalOffset { get; set; }
    }
}
