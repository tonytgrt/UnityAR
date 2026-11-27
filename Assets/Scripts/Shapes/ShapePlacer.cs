using System.Collections.Generic;
using System.IO;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace UnityAR
{
    /// <summary>
    /// The kinds of shape the user can place.
    /// </summary>
    public enum ShapeType : byte
    {
        Cube,

        /// <summary>
        /// A flat panel, which can show a picture or play a video.
        /// </summary>
        Rectangle,
    }

    /// <summary>
    /// A shape placed in the room.
    /// </summary>
    public readonly struct PlacedShape
    {
        /// <summary>The kind of shape.</summary>
        public readonly ShapeType type;

        /// <summary>The shape's transform.</summary>
        public readonly Transform transform;

        /// <summary>The name of the media file a rectangle shows, or null.</summary>
        public readonly string media;

        public PlacedShape(ShapeType type, Transform transform, string media)
        {
            this.type = type;
            this.transform = transform;
            this.media = media;
        }
    }

    /// <summary>
    /// Places, moves and scales shapes by pinching, and keeps track of the placed shapes so they can be saved with the
    /// room.
    /// </summary>
    /// <remarks>
    /// <para>Pinching on or next to a shape picks it up, and pinching anywhere else places a new shape of the selected
    /// type centered on the pinch and picks that up. A picked-up shape follows the pinch until the fingers open,
    /// keeping its rotation. New cubes are aligned with the world axes, and new rectangles stand upright facing the
    /// camera and show the selected media, if any.</para>
    /// <para>Pinching a shape that the other hand is holding scales and turns it. While both hands hold it, its size
    /// follows the distance between the pinches, scaling around the point between them, and it turns with the line
    /// between the pinches. Tilting both hands together turns it around that line. When one hand lets go, the other
    /// keeps moving it.</para>
    /// <para>Shapes are placed under the XR Origin's trackables parent, like the room mesh, so they stay fixed in the
    /// room when the world origin moves.</para>
    /// </remarks>
    public class ShapePlacer : MonoBehaviour
    {
        class Grab
        {
            public Transform shape;
            public Vector3 offset;
        }

        class TwoHandHold
        {
            public Transform shape;
            public float startDistance;
            public Vector3 startScale;
            public Vector3 startOffset;
            public Quaternion startRotation;
            public Vector3 startAxis;
            public Vector3 startTwistReference;
        }

        // Pinches closer together than this when a two-hand hold starts are treated as this far apart, so a small
        // change in distance doesn't make the shape jump in size.
        const float k_MinHoldStartDistance = 0.05f;

        // How far the hands' combined pointing direction has to be from the line between them, as a fraction, for it
        // to show how the hands are tilted around that line.
        const float k_MinTwistReferenceLength = 0.2f;

        [SerializeField]
        XROrigin m_XROrigin;

        [SerializeField]
        HandPinch m_HandPinch;

        [SerializeField]
        StatusToast m_Status;

        [SerializeField]
        Material m_CubeMaterial;

        [SerializeField]
        [Tooltip("Material for rectangles. Should render both faces, so rectangles can be seen from behind.")]
        Material m_RectangleMaterial;

        [SerializeField]
        [Tooltip("Edge length of new cubes, in meters.")]
        float m_CubeSize = 0.05f;

        [SerializeField]
        [Tooltip("Width and height of new rectangles, in meters.")]
        Vector2 m_RectangleSize = new Vector2(0.32f, 0.18f);

        [SerializeField]
        [Tooltip("How far outside a shape, in meters, a pinch can start and still pick it up.")]
        float m_GrabMargin = 0.03f;

        [SerializeField]
        [Tooltip("Smallest width or height, in meters, that scaling with both hands can make a shape.")]
        float m_MinSize = 0.01f;

        [SerializeField]
        [Tooltip("Largest width or height, in meters, that scaling with both hands can make a shape.")]
        float m_MaxSize = 3f;

        readonly List<PlacedShape> m_Shapes = new List<PlacedShape>();
        readonly Dictionary<Handedness, Grab> m_Grabs = new Dictionary<Handedness, Grab>();
        TwoHandHold m_Hold;

        /// <summary>
        /// The placed shapes, oldest first.
        /// </summary>
        public IReadOnlyList<PlacedShape> shapes => m_Shapes;

        /// <summary>
        /// The type of shape a pinch in empty space places.
        /// </summary>
        public ShapeType selectedType { get; private set; }

        /// <summary>
        /// The name of the media file new rectangles show, or null for none.
        /// </summary>
        public string selectedMedia { get; private set; }

        /// <summary>
        /// Switches the type of shape a pinch in empty space places.
        /// </summary>
        public void ToggleSelectedType()
        {
            selectedType = selectedType == ShapeType.Cube ? ShapeType.Rectangle : ShapeType.Cube;
            m_Status.Show($"Pinching in empty space now places a {selectedType.ToString().ToLowerInvariant()}.");
        }

        /// <summary>
        /// Switches the media new rectangles show to the next file in the media folder, or to none after the last.
        /// </summary>
        public void CycleSelectedMedia()
        {
            var files = MediaLibrary.ListFiles();
            if (files.Count == 0)
            {
                selectedMedia = null;
                m_Status.Show($"No pictures or videos found. Copy them to {MediaLibrary.folderPath}.");
                return;
            }

            // Cycles through the files, then none.
            var index = selectedMedia == null ? -1 : files.IndexOf(selectedMedia);
            selectedMedia = index + 1 < files.Count ? files[index + 1] : null;
            m_Status.Show(selectedMedia == null ? "New rectangles are blank." : $"New rectangles show {selectedMedia}.");
        }

        void Start()
        {
            var files = MediaLibrary.ListFiles();
            selectedMedia = files.Count > 0 ? files[0] : null;
            Debug.Log($"[ShapePlacer] Media folder {MediaLibrary.folderPath}: {string.Join(", ", files)}");
        }

        void OnEnable()
        {
            m_HandPinch.pinchStarted += OnPinchStarted;
            m_HandPinch.pinchEnded += OnPinchEnded;
        }

        void OnDisable()
        {
            m_HandPinch.pinchStarted -= OnPinchStarted;
            m_HandPinch.pinchEnded -= OnPinchEnded;
            m_Grabs.Clear();
            m_Hold = null;
        }

        void Update()
        {
            UpdateTwoHandHold();

            foreach (var pair in m_Grabs)
            {
                var grab = pair.Value;
                if (grab.shape == null || (m_Hold != null && grab.shape == m_Hold.shape))
                    continue;
                if (m_HandPinch.TryGetPinchPoint(pair.Key, out var point))
                    grab.shape.position = point + grab.offset;
            }
        }

        void UpdateTwoHandHold()
        {
            if (m_Hold == null || m_Hold.shape == null)
                return;
            if (!m_HandPinch.TryGetPinchPoint(Handedness.Left, out var left) ||
                !m_HandPinch.TryGetPinchPoint(Handedness.Right, out var right))
                return;

            // Uniform, so rectangles keep their aspect ratio. Limited by the smaller and larger of width and height.
            var startScale = m_Hold.startScale;
            var smallerEdge = Mathf.Min(startScale.x, startScale.y);
            var largerEdge = Mathf.Max(startScale.x, startScale.y);
            var factor = Mathf.Clamp(
                Vector3.Distance(left, right) / m_Hold.startDistance,
                m_MinSize / smallerEdge, m_MaxSize / largerEdge);
            var turn = GetTwoHandTurn(m_Hold, left, right);

            // Scale and turn around the point between the pinches, so the shape moves with both hands evenly.
            var shape = m_Hold.shape;
            shape.localScale = startScale * factor;
            shape.rotation = turn * m_Hold.startRotation;
            shape.position = (left + right) * 0.5f + turn * (m_Hold.startOffset * factor);
        }

        // How far the hands have turned since the two-hand hold started.
        Quaternion GetTwoHandTurn(TwoHandHold hold, Vector3 left, Vector3 right)
        {
            // Swing: the line between the pinches, from where it started to where it is now.
            var axis = (right - left).normalized;
            var swing = Quaternion.FromToRotation(hold.startAxis, axis);

            // Twist around that line, which the pinch points alone can't show: follow how the hands are tilted.
            if (hold.startTwistReference == Vector3.zero || !TryGetTwistReference(axis, out var reference))
                return swing;
            var swungReference = Vector3.ProjectOnPlane(swing * hold.startTwistReference, axis);
            var twistAngle = Vector3.SignedAngle(swungReference, reference, axis);
            return Quaternion.AngleAxis(twistAngle, axis) * swing;
        }

        // The direction both hands point, across the line between them, which turns as the hands tilt around it.
        bool TryGetTwistReference(Vector3 axis, out Vector3 reference)
        {
            reference = Vector3.zero;
            if (!m_HandPinch.TryGetPinchDirection(Handedness.Left, out var leftDirection) ||
                !m_HandPinch.TryGetPinchDirection(Handedness.Right, out var rightDirection))
                return false;

            var across = Vector3.ProjectOnPlane((leftDirection + rightDirection) * 0.5f, axis);
            if (across.magnitude < k_MinTwistReferenceLength)
                return false;
            reference = across.normalized;
            return true;
        }

        void OnPinchStarted(Handedness hand, Vector3 point)
        {
            var shape = FindShapeToGrab(point);
            if (shape == null)
            {
                shape = PlaceNew(selectedType, point);
                Debug.Log($"[ShapePlacer] Placed {shape.name} at {point:F3}");
                m_Status.Show($"{shape.name} placed. Pinch a shape to move it, or with both hands to scale and turn it. Press Save to image to save the shapes with the room.");
            }
            else
            {
                Debug.Log($"[ShapePlacer] {hand} hand picked up {shape.name}");
            }

            m_Grabs[hand] = new Grab { shape = shape, offset = shape.position - point };

            var otherHand = hand == Handedness.Left ? Handedness.Right : Handedness.Left;
            if (m_Grabs.TryGetValue(otherHand, out var otherGrab) && otherGrab.shape == shape &&
                m_HandPinch.TryGetPinchPoint(otherHand, out var otherPoint))
            {
                var left = hand == Handedness.Left ? point : otherPoint;
                var right = hand == Handedness.Left ? otherPoint : point;
                var axis = (right - left).normalized;
                m_Hold = new TwoHandHold
                {
                    shape = shape,
                    startDistance = Mathf.Max(Vector3.Distance(left, right), k_MinHoldStartDistance),
                    startScale = shape.localScale,
                    startOffset = shape.position - (left + right) * 0.5f,
                    startRotation = shape.rotation,
                    startAxis = axis,
                    startTwistReference = TryGetTwistReference(axis, out var reference) ? reference : Vector3.zero,
                };
                Debug.Log($"[ShapePlacer] Holding {shape.name} with both hands; twist {(m_Hold.startTwistReference != Vector3.zero ? "on" : "off")}");
                m_Status.Show("Move your hands apart or together to scale, or turn them to rotate, then let go.");
            }
        }

        void OnPinchEnded(Handedness hand)
        {
            if (!m_Grabs.Remove(hand, out var grab) || grab.shape == null)
                return;

            if (m_Hold != null && m_Hold.shape == grab.shape)
            {
                m_Hold = null;
                Debug.Log($"[ShapePlacer] Released {grab.shape.name} from both hands: {grab.shape.localScale.x:F3} x {grab.shape.localScale.y:F3} m, rotation {grab.shape.rotation.eulerAngles:F0}");

                // The other hand keeps holding the shape; measure its offset again, since the shape has changed size
                // and turned.
                var otherHand = hand == Handedness.Left ? Handedness.Right : Handedness.Left;
                if (m_Grabs.TryGetValue(otherHand, out var otherGrab) && m_HandPinch.TryGetPinchPoint(otherHand, out var otherPoint))
                    otherGrab.offset = otherGrab.shape.position - otherPoint;
                return;
            }

            Debug.Log($"[ShapePlacer] {hand} hand put down {grab.shape.name} at {grab.shape.position:F3}");
        }

        // The shape closest to the point, if the point is inside it or within the grab margin of its surface. A shape
        // held by the other hand counts too; pinching it with this hand scales it.
        Transform FindShapeToGrab(Vector3 point)
        {
            Transform closest = null;
            var closestDistance = m_GrabMargin;
            foreach (var placed in m_Shapes)
            {
                var shape = placed.transform;
                if (shape == null)
                    continue;

                // Measured in the shape's own axes, against its mesh bounds: a box for a cube, a flat box for a
                // rectangle.
                var local = Quaternion.Inverse(shape.rotation) * (point - shape.position);
                var halfExtents = Vector3.Scale(shape.GetComponent<MeshFilter>().sharedMesh.bounds.extents, shape.localScale);
                var outside = new Vector3(
                    Mathf.Max(Mathf.Abs(local.x) - halfExtents.x, 0f),
                    Mathf.Max(Mathf.Abs(local.y) - halfExtents.y, 0f),
                    Mathf.Max(Mathf.Abs(local.z) - halfExtents.z, 0f));
                var distance = outside.magnitude;
                if (distance <= closestDistance)
                {
                    closest = shape;
                    closestDistance = distance;
                }
            }
            return closest;
        }

        Transform PlaceNew(ShapeType type, Vector3 point)
        {
            if (type == ShapeType.Cube)
                return Place(type, new Pose(point, Quaternion.identity), Vector3.one * m_CubeSize);

            // A Unity quad's visible face points along its negative z axis, so pointing z away from the camera turns
            // it to face the camera. The world up keeps it upright.
            var facing = Quaternion.LookRotation(point - m_XROrigin.Camera.transform.position, Vector3.up);
            return Place(type, new Pose(point, facing), new Vector3(m_RectangleSize.x, m_RectangleSize.y, 1f), selectedMedia);
        }

        /// <summary>
        /// Places a shape.
        /// </summary>
        /// <param name="type">The kind of shape.</param>
        /// <param name="worldPose">The shape's center and rotation in world space.</param>
        /// <param name="scale">The shape's local scale: its edge lengths for a cube, its width and height for a
        /// rectangle.</param>
        /// <param name="media">For a rectangle, the name of a file in the media folder to show, or null.</param>
        /// <returns>The new shape.</returns>
        public Transform Place(ShapeType type, Pose worldPose, Vector3 scale, string media = null)
        {
            var shape = GameObject.CreatePrimitive(type == ShapeType.Cube ? PrimitiveType.Cube : PrimitiveType.Quad);
            shape.name = $"{type} {m_Shapes.Count + 1}";
            Destroy(shape.GetComponent<Collider>());
            shape.GetComponent<MeshRenderer>().sharedMaterial = type == ShapeType.Cube ? m_CubeMaterial : m_RectangleMaterial;

            var shapeTransform = shape.transform;
            shapeTransform.SetParent(m_XROrigin.TrackablesParent, false);
            shapeTransform.SetPositionAndRotation(worldPose.position, worldPose.rotation);
            shapeTransform.localScale = scale;

            if (type != ShapeType.Rectangle || string.IsNullOrEmpty(media))
            {
                media = null;
            }
            else if (!File.Exists(MediaLibrary.GetPath(media)))
            {
                Debug.LogWarning($"[ShapePlacer] {shape.name} should show {media}, which isn't in {MediaLibrary.folderPath}");
            }
            else
            {
                shape.AddComponent<RectangleMedia>().Show(media);
            }

            m_Shapes.Add(new PlacedShape(type, shapeTransform, media));
            return shapeTransform;
        }

        /// <summary>
        /// Removes all placed shapes.
        /// </summary>
        public void Clear()
        {
            foreach (var placed in m_Shapes)
            {
                if (placed.transform != null)
                    Destroy(placed.transform.gameObject);
            }
            m_Shapes.Clear();
            m_Grabs.Clear();
            m_Hold = null;
        }
    }
}
