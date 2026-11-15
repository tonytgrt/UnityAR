using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace UnityAR
{
    /// <summary>
    /// Places and moves cubes by pinching, and keeps track of the placed cubes so they can be saved with the room.
    /// </summary>
    /// <remarks>
    /// <para>Pinching on or next to a cube picks it up, and pinching anywhere else places a new cube centered on the
    /// pinch and picks that up. A picked-up cube follows the pinch until the fingers open, keeping its rotation.</para>
    /// <para>Pinching a cube that the other hand is holding scales it: while both hands hold it, its size follows the
    /// distance between the pinches, scaling around the point between them. When one hand lets go, the other keeps
    /// moving it.</para>
    /// <para>Cubes are placed under the XR Origin's trackables parent, like the room mesh, so they stay fixed in the
    /// room when the world origin moves. New cubes are aligned with the world axes.</para>
    /// </remarks>
    public class CubePlacer : MonoBehaviour
    {
        class Grab
        {
            public Transform cube;
            public Vector3 offset;
        }

        class TwoHandScale
        {
            public Transform cube;
            public float startDistance;
            public float startSize;
            public Vector3 startOffset;
        }

        // Pinches closer together than this when scaling starts are treated as this far apart, so a small change in
        // distance doesn't make the cube jump in size.
        const float k_MinScaleStartDistance = 0.05f;

        [SerializeField]
        XROrigin m_XROrigin;

        [SerializeField]
        HandPinch m_HandPinch;

        [SerializeField]
        StatusToast m_Status;

        [SerializeField]
        Material m_CubeMaterial;

        [SerializeField]
        [Tooltip("Edge length of new cubes, in meters.")]
        float m_CubeSize = 0.05f;

        [SerializeField]
        [Tooltip("How far outside a cube, in meters, a pinch can start and still pick it up.")]
        float m_GrabMargin = 0.03f;

        [SerializeField]
        [Tooltip("Smallest edge length, in meters, that scaling with both hands can make a cube.")]
        float m_MinCubeSize = 0.01f;

        [SerializeField]
        [Tooltip("Largest edge length, in meters, that scaling with both hands can make a cube.")]
        float m_MaxCubeSize = 1f;

        readonly List<Transform> m_Cubes = new List<Transform>();
        readonly Dictionary<Handedness, Grab> m_Grabs = new Dictionary<Handedness, Grab>();
        TwoHandScale m_Scale;

        /// <summary>
        /// The placed cubes, oldest first.
        /// </summary>
        public IReadOnlyList<Transform> cubes => m_Cubes;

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
            m_Scale = null;
        }

        void Update()
        {
            UpdateScale();

            foreach (var pair in m_Grabs)
            {
                var grab = pair.Value;
                if (grab.cube == null || (m_Scale != null && grab.cube == m_Scale.cube))
                    continue;
                if (m_HandPinch.TryGetPinchPoint(pair.Key, out var point))
                    grab.cube.position = point + grab.offset;
            }
        }

        void UpdateScale()
        {
            if (m_Scale == null || m_Scale.cube == null)
                return;
            if (!m_HandPinch.TryGetPinchPoint(Handedness.Left, out var left) ||
                !m_HandPinch.TryGetPinchPoint(Handedness.Right, out var right))
                return;

            var size = Mathf.Clamp(
                m_Scale.startSize * Vector3.Distance(left, right) / m_Scale.startDistance,
                m_MinCubeSize, m_MaxCubeSize);
            m_Scale.cube.localScale = Vector3.one * size;

            // Scale around the point between the pinches, so the cube grows away from both hands evenly.
            var midpoint = (left + right) * 0.5f;
            m_Scale.cube.position = midpoint + m_Scale.startOffset * (size / m_Scale.startSize);
        }

        void OnPinchStarted(Handedness hand, Vector3 point)
        {
            var cube = FindCubeToGrab(point);
            if (cube == null)
            {
                cube = Place(new Pose(point, Quaternion.identity), m_CubeSize);
                Debug.Log($"[CubePlacer] Placed cube {m_Cubes.Count} at {point:F3}");
                m_Status.Show($"Cube {m_Cubes.Count} placed. Pinch a cube to move it. Press Save to image to save the cubes with the room.");
            }
            else
            {
                Debug.Log($"[CubePlacer] {hand} hand picked up {cube.name}");
            }

            m_Grabs[hand] = new Grab { cube = cube, offset = cube.position - point };

            var otherHand = hand == Handedness.Left ? Handedness.Right : Handedness.Left;
            if (m_Grabs.TryGetValue(otherHand, out var otherGrab) && otherGrab.cube == cube &&
                m_HandPinch.TryGetPinchPoint(otherHand, out var otherPoint))
            {
                m_Scale = new TwoHandScale
                {
                    cube = cube,
                    startDistance = Mathf.Max(Vector3.Distance(point, otherPoint), k_MinScaleStartDistance),
                    startSize = cube.localScale.x,
                    startOffset = cube.position - (point + otherPoint) * 0.5f,
                };
                Debug.Log($"[CubePlacer] Scaling {cube.name} with both hands");
                m_Status.Show("Scaling the cube. Move your hands apart or together, then let go.");
            }
        }

        void OnPinchEnded(Handedness hand)
        {
            if (!m_Grabs.Remove(hand, out var grab) || grab.cube == null)
                return;

            if (m_Scale != null && m_Scale.cube == grab.cube)
            {
                m_Scale = null;
                Debug.Log($"[CubePlacer] Scaled {grab.cube.name} to {grab.cube.localScale.x:F3} m");

                // The other hand keeps holding the cube; measure its offset again, since the cube has changed size.
                var otherHand = hand == Handedness.Left ? Handedness.Right : Handedness.Left;
                if (m_Grabs.TryGetValue(otherHand, out var otherGrab) && m_HandPinch.TryGetPinchPoint(otherHand, out var otherPoint))
                    otherGrab.offset = otherGrab.cube.position - otherPoint;
                return;
            }

            Debug.Log($"[CubePlacer] {hand} hand put down {grab.cube.name} at {grab.cube.position:F3}");
        }

        // The cube closest to the point, if the point is inside it or within the grab margin of its surface. A cube
        // held by the other hand counts too; pinching it with this hand scales it.
        Transform FindCubeToGrab(Vector3 point)
        {
            Transform closest = null;
            var closestDistance = m_GrabMargin;
            foreach (var cube in m_Cubes)
            {
                if (cube == null)
                    continue;

                var local = Quaternion.Inverse(cube.rotation) * (point - cube.position);
                var halfSize = cube.localScale.x * 0.5f;
                var outside = new Vector3(
                    Mathf.Max(Mathf.Abs(local.x) - halfSize, 0f),
                    Mathf.Max(Mathf.Abs(local.y) - halfSize, 0f),
                    Mathf.Max(Mathf.Abs(local.z) - halfSize, 0f));
                var distance = outside.magnitude;
                if (distance <= closestDistance)
                {
                    closest = cube;
                    closestDistance = distance;
                }
            }
            return closest;
        }

        /// <summary>
        /// Places a cube.
        /// </summary>
        /// <param name="worldPose">The cube's center and rotation in world space.</param>
        /// <param name="size">The length of the cube's edges, in meters.</param>
        /// <returns>The new cube.</returns>
        public Transform Place(Pose worldPose, float size)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = $"Cube {m_Cubes.Count + 1}";
            Destroy(cube.GetComponent<Collider>());
            cube.GetComponent<MeshRenderer>().sharedMaterial = m_CubeMaterial;

            var cubeTransform = cube.transform;
            cubeTransform.SetParent(m_XROrigin.TrackablesParent, false);
            cubeTransform.SetPositionAndRotation(worldPose.position, worldPose.rotation);
            cubeTransform.localScale = Vector3.one * size;
            m_Cubes.Add(cubeTransform);
            return cubeTransform;
        }

        /// <summary>
        /// Removes all placed cubes.
        /// </summary>
        public void Clear()
        {
            foreach (var cube in m_Cubes)
            {
                if (cube != null)
                    Destroy(cube.gameObject);
            }
            m_Cubes.Clear();
            m_Grabs.Clear();
            m_Scale = null;
        }
    }
}
