using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Hands;

namespace UnityAR
{
    /// <summary>
    /// A shelf of shapes in front of the user, below their line of sight, to drag new shapes from.
    /// </summary>
    /// <remarks>
    /// <para>The shelf shows one of each <see cref="ShapeType"/>. Pinching one starts a new shape of that type, which
    /// <see cref="ShapePlacer"/> places and the pinch then carries away. A slot grows a little while a hand is near it,
    /// to show that a pinch there picks it.</para>
    /// <para>The shelf stays the same distance in front of the user as they move, and turns to follow them only once
    /// they have turned well away from it, so it doesn't swing around with every glance. It holds still while a shape
    /// is being held, so it doesn't move under a shape being placed.</para>
    /// <para>Pinching the shelf outside its slots drags it. When it is let go, it keeps its new distance, height and
    /// angle from the user, and follows them from there.</para>
    /// <para>A shape let go inside the shelf's frame is deleted (see <see cref="ShapePlacer"/>). The frame turns red while
    /// <see cref="deleteWarning"/> is set, to warn of it.</para>
    /// </remarks>
    public class ShapeArsenal : MonoBehaviour
    {
        class Slot
        {
            public ShapeType type;
            public Transform preview;
            public Vector3 previewScale;
        }

        static readonly ShapeType[] k_Types = { ShapeType.Cube, ShapeType.Rectangle, ShapeType.Target };
        const float k_SlotSpacing = 0.11f;
        const float k_FrameHeight = 0.12f;
        const float k_FrameLineWidth = 0.002f;
        const float k_LabelHeight = -0.045f;
        const float k_LabelFontSize = 0.12f;
        const float k_HoverScale = 1.25f;
        const float k_CubeTilt = 20f;
        const float k_CubeSpinSpeed = 30f;

        // How quickly the shelf turns to follow the user once it has started to, as a smoothing time in seconds, and
        // how close it gets before it stops.
        const float k_FollowSmoothTime = 0.25f;
        const float k_FollowDoneAngle = 2f;

        // How far in front of and behind the shelf, and how far outside its frame, a point still counts as inside it.
        const float k_FrameDepth = 0.05f;
        const float k_FrameMargin = 0.01f;

        // Limits on where the shelf can be moved to, relative to the user's head, in meters.
        const float k_MinDistance = 0.2f;
        const float k_MaxDistance = 1f;
        const float k_MinDrop = -0.3f;
        const float k_MaxDrop = 0.7f;

        [SerializeField]
        XROrigin m_XROrigin;

        [SerializeField]
        ShapePlacer m_Shapes;

        [SerializeField]
        HandPinch m_HandPinch;

        [SerializeField]
        [Tooltip("Material for the shelf's frame. Must use vertex colors.")]
        Material m_FrameMaterial;

        [SerializeField]
        Color m_FrameColor = new Color(0.3f, 0.85f, 0.7f);

        [SerializeField]
        [Tooltip("Color of the frame while letting go of a shape would delete it.")]
        Color m_DeleteColor = new Color(1f, 0.3f, 0.25f);

        [SerializeField]
        [Tooltip("Distance of the shelf in front of the user's head, in meters.")]
        float m_Distance = 0.45f;

        [SerializeField]
        [Tooltip("How far below the user's eyes the shelf is, in meters.")]
        float m_Drop = 0.25f;

        [SerializeField]
        [Tooltip("How far, in degrees, the user can turn away from the shelf before it turns to follow.")]
        float m_FollowAngle = 40f;

        [SerializeField]
        [Tooltip("How far from the center of a slot, in meters, a pinch picks its shape.")]
        float m_PickRadius = 0.055f;

        readonly List<Slot> m_Slots = new List<Slot>();
        Transform m_Root;
        LineRenderer m_Frame;
        Vector2 m_FrameSize;
        float m_YawOffset;
        Handedness? m_MovingHand;
        Vector3 m_MoveOffset;
        float m_Yaw;
        bool m_Placed;
        bool m_Following;

        /// <summary>
        /// Whether to warn, by turning the frame red, that letting go of a shape now would delete it.
        /// </summary>
        public bool deleteWarning { get; set; }

        /// <summary>
        /// Whether a point is inside the shelf's frame.
        /// </summary>
        public bool Contains(Vector3 point)
        {
            if (m_Root == null)
                return false;
            var local = m_Root.InverseTransformPoint(point);
            return Mathf.Abs(local.x) <= m_FrameSize.x * 0.5f + k_FrameMargin &&
                Mathf.Abs(local.y) <= m_FrameSize.y * 0.5f + k_FrameMargin &&
                Mathf.Abs(local.z) <= k_FrameDepth;
        }

        /// <summary>
        /// Starts dragging the shelf with a pinch, if the pinch is inside its frame.
        /// </summary>
        public bool TryStartMove(Handedness hand, Vector3 point)
        {
            if (m_MovingHand.HasValue || !Contains(point))
                return false;
            m_MovingHand = hand;
            m_MoveOffset = m_Root.position - point;
            return true;
        }

        /// <summary>
        /// Stops dragging the shelf, if this hand was dragging it, and keeps its new place relative to the user.
        /// </summary>
        public void EndMove(Handedness hand)
        {
            if (m_MovingHand != hand)
                return;
            m_MovingHand = null;

            var head = m_XROrigin.Camera.transform;
            var toShelf = m_Root.position - head.position;
            var across = Vector3.ProjectOnPlane(toShelf, Vector3.up);
            m_Distance = Mathf.Clamp(across.magnitude, k_MinDistance, k_MaxDistance);
            m_Drop = Mathf.Clamp(-toShelf.y, k_MinDrop, k_MaxDrop);
            if (across.sqrMagnitude > 1e-4f)
                m_YawOffset = Mathf.DeltaAngle(m_Yaw, Mathf.Atan2(across.x, across.z) * Mathf.Rad2Deg);
            Debug.Log($"[ShapeArsenal] Moved to {m_Distance:F2} m away, {m_Drop:F2} m below eye level, {m_YawOffset:F0} degrees to the side");
        }

        /// <summary>
        /// Gets the type of shape whose slot a point is in, if any.
        /// </summary>
        public bool TryGetShapeAt(Vector3 point, out ShapeType type)
        {
            type = default;
            var found = false;
            var closestDistance = m_PickRadius;
            foreach (var slot in m_Slots)
            {
                var distance = Vector3.Distance(point, slot.preview.position);
                if (distance <= closestDistance)
                {
                    type = slot.type;
                    closestDistance = distance;
                    found = true;
                }
            }
            return found;
        }

        void Start()
        {
            // Under the XR Origin, so the shelf moves with the user's view when the world origin moves.
            m_Root = new GameObject("Shape Arsenal").transform;
            m_Root.SetParent(m_XROrigin.TrackablesParent, false);

            for (var i = 0; i < k_Types.Length; i++)
            {
                var type = k_Types[i];
                var x = (i - (k_Types.Length - 1) * 0.5f) * k_SlotSpacing;
                var preview = m_Shapes.CreateShapeObject(type).transform;
                preview.name = $"{type} Slot";
                preview.SetParent(m_Root, false);
                preview.localPosition = new Vector3(x, 0.01f, 0f);
                preview.localScale = GetPreviewScale(type);
                m_Slots.Add(new Slot { type = type, preview = preview, previewScale = preview.localScale });
                CreateLabel(type.ToString(), new Vector3(x, k_LabelHeight, 0f));
            }

            m_FrameSize = new Vector2(k_Types.Length * k_SlotSpacing, k_FrameHeight);
            CreateFrame(m_FrameSize.x, m_FrameSize.y);
        }

        static Vector3 GetPreviewScale(ShapeType type)
        {
            return type switch
            {
                ShapeType.Cube => Vector3.one * 0.04f,
                ShapeType.Rectangle => new Vector3(0.08f, 0.045f, 1f),
                _ => new Vector3(0.06f, 0.06f, 1f),
            };
        }

        void LateUpdate()
        {
            if (m_Root == null)
                return;

            // Hold still while a shape is held, so a shape taken from the shelf doesn't have it move underneath.
            if (m_MovingHand.HasValue)
                FollowPinch(m_MovingHand.Value);
            else if (!m_Shapes.isHolding)
                FollowUser();
            UpdateSlots();

            var frameColor = deleteWarning ? m_DeleteColor : m_FrameColor;
            m_Frame.startColor = frameColor;
            m_Frame.endColor = frameColor;
        }

        void FollowPinch(Handedness hand)
        {
            if (!m_HandPinch.TryGetPinchPoint(hand, out var point))
                return;
            var center = point + m_MoveOffset;
            var head = m_XROrigin.Camera.transform;
            m_Root.SetPositionAndRotation(center, Quaternion.LookRotation(center - head.position, Vector3.up));
        }

        void FollowUser()
        {
            var head = m_XROrigin.Camera.transform;
            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude > 1e-4f)
            {
                var headYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
                var offset = Mathf.Abs(Mathf.DeltaAngle(m_Yaw, headYaw));
                if (!m_Placed)
                {
                    m_Yaw = headYaw;
                    m_Placed = true;
                }
                else if (m_Following || offset > m_FollowAngle)
                {
                    m_Following = offset > k_FollowDoneAngle;
                    m_Yaw = Mathf.LerpAngle(m_Yaw, headYaw, 1f - Mathf.Exp(-Time.deltaTime / k_FollowSmoothTime));
                }
            }

            // In front of the user, or as far to the side as it was moved, and below their eyes, turned to face their
            // eyes.
            var direction = Quaternion.Euler(0f, m_Yaw + m_YawOffset, 0f) * Vector3.forward;
            var center = head.position + direction * m_Distance + Vector3.down * m_Drop;
            m_Root.SetPositionAndRotation(center, Quaternion.LookRotation(center - head.position, Vector3.up));
        }

        void UpdateSlots()
        {
            var leftTracked = m_HandPinch.TryGetHandPoint(Handedness.Left, out var left);
            var rightTracked = m_HandPinch.TryGetHandPoint(Handedness.Right, out var right);
            foreach (var slot in m_Slots)
            {
                var position = slot.preview.position;
                var hovered = (leftTracked && Vector3.Distance(left, position) <= m_PickRadius) ||
                    (rightTracked && Vector3.Distance(right, position) <= m_PickRadius);
                slot.preview.localScale = hovered ? slot.previewScale * k_HoverScale : slot.previewScale;

                // A turning cube, so it reads as a cube rather than a square.
                if (slot.type == ShapeType.Cube)
                    slot.preview.localRotation = Quaternion.Euler(k_CubeTilt, Time.time * k_CubeSpinSpeed, 0f);
            }
        }

        void CreateLabel(string text, Vector3 localPosition)
        {
            var labelObject = new GameObject($"{text} Label", typeof(TextMeshPro));
            labelObject.transform.SetParent(m_Root, false);
            labelObject.transform.localPosition = localPosition;

            var label = labelObject.GetComponent<TextMeshPro>();
            label.text = text;
            label.fontSize = k_LabelFontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.rectTransform.sizeDelta = new Vector2(k_SlotSpacing, 0.02f);
            label.color = m_FrameColor;
        }

        void CreateFrame(float width, float height)
        {
            var frameObject = new GameObject("Frame");
            frameObject.transform.SetParent(m_Root, false);

            var frame = frameObject.AddComponent<LineRenderer>();
            m_Frame = frame;
            frame.useWorldSpace = false;
            frame.loop = true;
            frame.positionCount = 4;
            var halfWidth = width * 0.5f;
            var top = height * 0.5f;
            var bottom = -height * 0.5f;
            frame.SetPosition(0, new Vector3(-halfWidth, bottom, 0f));
            frame.SetPosition(1, new Vector3(halfWidth, bottom, 0f));
            frame.SetPosition(2, new Vector3(halfWidth, top, 0f));
            frame.SetPosition(3, new Vector3(-halfWidth, top, 0f));
            frame.widthMultiplier = k_FrameLineWidth;
            frame.sharedMaterial = m_FrameMaterial;
            frame.startColor = m_FrameColor;
            frame.endColor = m_FrameColor;
            frame.shadowCastingMode = ShadowCastingMode.Off;
            frame.receiveShadows = false;
        }
    }
}
