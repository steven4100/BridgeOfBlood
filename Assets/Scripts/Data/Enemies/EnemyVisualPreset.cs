using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace BridgeOfBlood.Data.Enemies
{
	[System.Serializable]
	public struct EnemyVisualConfig
	{
		public float headRadius;

		[Range(0f, 1f)]
		[Tooltip("Inner circle radius as a fraction of the head radius.")]
		public float innerHeadRadius;

		public float armRadius;
		public float legRadius;

		[Tooltip("World units the drawn head slides along the torso up axis. Presentation only; the Verlet head particle is unchanged.")]
		public float headBobAmplitude;

		[Tooltip("Full bob cycles per second. 0 freezes the head at rest.")]
		public float headBobFrequency;

		[Tooltip("World units the inner head circle may slide from the head center toward the mouse.")]
		public float innerHeadLookMaxOffset;

		[Tooltip("World distance from the head to the mouse look point below which the eye stays centered.")]
		public float innerHeadLookMinDistance;

		public static EnemyVisualConfig Default => new EnemyVisualConfig
		{
			headRadius = 0.16f,
			innerHeadRadius = 0.45f,
			armRadius = 0.05f,
			legRadius = 0.05f,
			headBobAmplitude = 0.03f,
			headBobFrequency = 0.6f,
			innerHeadLookMaxOffset = 0.06f,
			innerHeadLookMinDistance = 0.5f
		};

		/// <summary>Every world-unit distance multiplied by <paramref name="scale"/>. The eye fraction and bob frequency stay put.</summary>
		public EnemyVisualConfig Scaled(float scale)
		{
			EnemyVisualConfig scaled = this;
			scaled.headRadius *= scale;
			scaled.armRadius *= scale;
			scaled.legRadius *= scale;
			scaled.headBobAmplitude *= scale;
			scaled.innerHeadLookMaxOffset *= scale;
			scaled.innerHeadLookMinDistance *= scale;
			return scaled;
		}
	}

	[System.Serializable]
	public struct EnemyDebugSkeletonVisualationConfig
	{
		public float headRadius;
		public float capsuleRadius;

		public static EnemyDebugSkeletonVisualationConfig Default => new EnemyDebugSkeletonVisualationConfig
		{
			headRadius = 0.16f,
			capsuleRadius = 0.05f
		};
	}

	/// <summary>Control-point placement and stroke width for the screen-space enemy strokes.</summary>
	[System.Serializable]
	public struct EnemyStrokeConfig
	{
		[Tooltip("Offset of each stroke's control point from its shoulder–hip midpoint. +X pushes away from the body on both sides; +Y points from the hip to the shoulder midpoint.")]
		public Vector2 controlPointOffset;

		[Tooltip("World-space stroke half-width at the control point.")]
		public float controlPointRadius;

		[Tooltip("World-space stroke half-width at the hand and foot.")]
		public float endRadius;

		[Tooltip("World units added beyond the stroke so the antialiased edge is not clipped by the quad.")]
		public float edgeMargin;

		public static EnemyStrokeConfig Default => new EnemyStrokeConfig
		{
			controlPointRadius = 0.08f,
			endRadius = 0.03f,
			edgeMargin = 0.05f
		};

		/// <summary>Offset, widths, and margin multiplied by <paramref name="scale"/>.</summary>
		public EnemyStrokeConfig Scaled(float scale) => new EnemyStrokeConfig
		{
			controlPointOffset = controlPointOffset * scale,
			controlPointRadius = controlPointRadius * scale,
			endRadius = endRadius * scale,
			edgeMargin = edgeMargin * scale
		};
	}

	/// <summary>Colors for the screen-space limbs and the two head circles.</summary>
	[System.Serializable]
	public struct EnemyColorConfig
	{
		public Color limb;
		public Color head;
		public Color innerHead;

		public static EnemyColorConfig Default => new EnemyColorConfig
		{
			limb = Color.white,
			head = Color.white,
			innerHead = new Color(0.25f, 0.02f, 0.03f, 1f)
		};
	}

	/// <summary>Authoring preset for one enemy look: skeleton, pose, stroke, and debug skeleton.</summary>
	[CreateAssetMenu(fileName = "EnemyVisualPreset", menuName = "BridgeOfBlood/Enemies/Enemy Visual Preset")]
	public class EnemyVisualPreset : ScriptableObject
	{
		[Tooltip("Uniform size multiplier. Scales every length below (skeleton, knee distance, head, strokes, bob, eye look); angles, colors, and frequencies stay put.")]
		[Min(0.01f)]
		public float scale = 1f;

		public EnemySkeletonConfig skeleton = EnemySkeletonConfig.Default;
		public EnemyOriginalPoseConfig originalPose = EnemyOriginalPoseConfig.Default;
		public EnemyJointLimitConfig jointLimits = EnemyJointLimitConfig.Default;
		public EnemyVisualConfig visual = EnemyVisualConfig.Default;
		public EnemyStrokeConfig stroke = EnemyStrokeConfig.Default;
		public EnemyColorConfig colors = EnemyColorConfig.Default;
		public EnemyDebugSkeletonVisualationConfig debugSkeleton = EnemyDebugSkeletonVisualationConfig.Default;

		public EnemySkeletonConfig ScaledSkeleton => skeleton.Scaled(scale);
		public EnemyOriginalPoseConfig ScaledOriginalPose => originalPose.Scaled(scale);
		public EnemyVisualConfig ScaledVisual => visual.Scaled(scale);
		public EnemyStrokeConfig ScaledStroke => stroke.Scaled(scale);

		void OnValidate()
		{
			scale = Mathf.Max(scale, 0.01f);
			visual.headRadius = Mathf.Max(visual.headRadius, 0f);
			visual.innerHeadRadius = Mathf.Clamp01(visual.innerHeadRadius);
			visual.armRadius = Mathf.Max(visual.armRadius, 0f);
			visual.legRadius = Mathf.Max(visual.legRadius, 0f);
			visual.headBobAmplitude = Mathf.Max(visual.headBobAmplitude, 0f);
			visual.headBobFrequency = Mathf.Max(visual.headBobFrequency, 0f);
			visual.innerHeadLookMaxOffset = Mathf.Max(visual.innerHeadLookMaxOffset, 0f);
			visual.innerHeadLookMinDistance = Mathf.Max(visual.innerHeadLookMinDistance, 0f);
			stroke.controlPointRadius = Mathf.Max(stroke.controlPointRadius, 0f);
			stroke.endRadius = Mathf.Max(stroke.endRadius, 0f);
			stroke.edgeMargin = Mathf.Max(stroke.edgeMargin, 0f);
			debugSkeleton.headRadius = Mathf.Max(debugSkeleton.headRadius, 0f);
			debugSkeleton.capsuleRadius = Mathf.Max(debugSkeleton.capsuleRadius, 0f);

			// A paused editor does not tick Update, so the debug controller would keep the last pose and strokes.
			// One player-loop step reads this asset again and repaints the Game view.
#if UNITY_EDITOR
			if (Application.isPlaying)
				EditorApplication.QueuePlayerLoopUpdate();
#endif
		}
	}
}
