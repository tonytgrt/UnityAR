using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace UnityAR
{
    /// <summary>
    /// The pictures and videos rectangles can show: the files in the Media folder of the app's storage.
    /// </summary>
    /// <remarks>
    /// On Android the folder is <c>Android/data/&lt;package&gt;/files/Media/</c> in the phone's shared storage. The app
    /// needs no permission to read it, and files can be copied in from a computer with <c>adb push</c> or USB file
    /// transfer. Videos play with Unity's <see cref="UnityEngine.Video.VideoPlayer"/>, so any format the phone can
    /// decode works, such as H.264 or H.265 in MP4 or MOV files.
    /// </remarks>
    public static class MediaLibrary
    {
        const string k_FolderName = "Media";
        static readonly string[] k_VideoExtensions = { ".mp4", ".m4v", ".mov", ".3gp", ".webm", ".mkv" };
        static readonly string[] k_ImageExtensions = { ".jpg", ".jpeg", ".png" };

        /// <summary>
        /// The folder media files are read from.
        /// </summary>
        public static string folderPath => Path.Combine(Application.persistentDataPath, k_FolderName);

        /// <summary>
        /// Lists the names of the pictures and videos in the media folder, sorted. Creates the folder if it's missing.
        /// </summary>
        public static List<string> ListFiles()
        {
            Directory.CreateDirectory(folderPath);
            var names = new List<string>();
            foreach (var path in Directory.GetFiles(folderPath))
            {
                var name = Path.GetFileName(path);
                if (IsVideo(name) || IsImage(name))
                    names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>
        /// The full path of a file in the media folder.
        /// </summary>
        public static string GetPath(string fileName) => Path.Combine(folderPath, fileName);

        /// <summary>
        /// Whether a file name has a video extension.
        /// </summary>
        public static bool IsVideo(string fileName) => HasExtension(fileName, k_VideoExtensions);

        /// <summary>
        /// Whether a file name has a picture extension.
        /// </summary>
        public static bool IsImage(string fileName) => HasExtension(fileName, k_ImageExtensions);

        static bool HasExtension(string fileName, string[] extensions)
        {
            var extension = Path.GetExtension(fileName);
            foreach (var candidate in extensions)
            {
                if (string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }
}
