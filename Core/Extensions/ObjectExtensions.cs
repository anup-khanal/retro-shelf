using System;
using System.IO;
using System.Linq;

namespace EverLoader.Extensions
{
    public static class ObjectExtensions
    {
        /// <summary>
        /// Checks if an object is in an array.
        /// Example: number.In(3, 4, 7) returns true if number equals 3, 4 or 7.
        /// </summary>
        public static bool In<T>(this T item, params T[] checklist)
        {
            return checklist.Contains(item);
        }

        public static void Show<T>(this IProgress<T> progress, T msg)
        {
            progress?.Report(msg);
        }

        public static FileInfo CopyToOverwriteIfNewer(this FileInfo sourceFile, string destFilePath)
        {
            var destFile = new FileInfo(destFilePath);
            if (!destFile.Exists || sourceFile.LastWriteTime > destFile.LastWriteTime)
            {
                return sourceFile.CopyTo(destFilePath, overwrite: true);
            }
            return null;
        }
    }
}
