using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace UnityAR
{
    /// <summary>
    /// Shows a picture or loops a video from the <see cref="MediaLibrary"/> on a rectangle.
    /// </summary>
    /// <remarks>
    /// The rectangle keeps its width and takes the height that matches the media's aspect ratio. A video's sound plays
    /// from the rectangle's position.
    /// </remarks>
    [RequireComponent(typeof(MeshRenderer))]
    public class RectangleMedia : MonoBehaviour
    {
        static readonly int k_BaseMap = Shader.PropertyToID("_BaseMap");
        static readonly int k_BaseColor = Shader.PropertyToID("_BaseColor");

        Material m_Material;
        Texture2D m_Picture;

        /// <summary>
        /// The name of the media file shown, in the media folder.
        /// </summary>
        public string fileName { get; private set; }

        /// <summary>
        /// Starts showing a file from the media folder.
        /// </summary>
        public void Show(string mediaFileName)
        {
            fileName = mediaFileName;

            // An instance of the rectangle material, so each rectangle shows its own media. White, so the
            // material's tint doesn't color it.
            m_Material = GetComponent<MeshRenderer>().material;
            m_Material.SetColor(k_BaseColor, Color.white);

            var path = MediaLibrary.GetPath(mediaFileName);
            if (MediaLibrary.IsVideo(mediaFileName))
                PlayVideo(path);
            else
                ShowPicture(path);
        }

        void PlayVideo(string path)
        {
            var audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 1f;

            var player = gameObject.AddComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.source = VideoSource.Url;
            // A plain path rather than a file:// URL, which Android's player rejects for some formats.
            player.url = path;
            player.isLooping = true;
            player.renderMode = VideoRenderMode.MaterialOverride;
            player.targetMaterialRenderer = GetComponent<MeshRenderer>();
            player.targetMaterialProperty = "_BaseMap";
            player.audioOutputMode = VideoAudioOutputMode.AudioSource;
            player.EnableAudioTrack(0, true);
            player.SetTargetAudioSource(0, audioSource);
            player.errorReceived += OnVideoError;
            player.prepareCompleted += OnVideoPrepared;
            player.Prepare();
        }

        void OnVideoPrepared(VideoPlayer player)
        {
            var aspect = (float)player.pixelAspectRatioNumerator / Mathf.Max(1u, player.pixelAspectRatioDenominator);
            FitHeight(player.width * aspect, player.height);
            player.Play();
            Debug.Log($"[RectangleMedia] Playing {fileName} on {name}: {player.width} x {player.height}, {player.frameRate:F0} fps, {player.length:F1} s");
        }

        void OnVideoError(VideoPlayer player, string message)
        {
            Debug.LogError($"[RectangleMedia] Can't play {fileName} on {name}: {message}");
        }

        void ShowPicture(string path)
        {
            m_Picture = new Texture2D(2, 2);
            if (!m_Picture.LoadImage(File.ReadAllBytes(path)))
            {
                Debug.LogError($"[RectangleMedia] Can't read the picture {fileName}");
                return;
            }

            m_Material.SetTexture(k_BaseMap, m_Picture);
            FitHeight(m_Picture.width, m_Picture.height);
            Debug.Log($"[RectangleMedia] Showing {fileName} on {name}: {m_Picture.width} x {m_Picture.height}");
        }

        void FitHeight(float mediaWidth, float mediaHeight)
        {
            if (mediaWidth <= 0f || mediaHeight <= 0f)
                return;
            var scale = transform.localScale;
            scale.y = scale.x * mediaHeight / mediaWidth;
            transform.localScale = scale;
        }

        void OnDestroy()
        {
            if (m_Material != null)
                Destroy(m_Material);
            if (m_Picture != null)
                Destroy(m_Picture);
        }
    }
}
