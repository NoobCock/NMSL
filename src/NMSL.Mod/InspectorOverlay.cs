using System;
using System.Collections.Generic;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// World-space data overlay for the replay inspector, attached to the taken
    /// spectator camera so OnPostRender fires with that camera's matrices
    /// already active - GL immediate-mode vertices in plain world coordinates
    /// render correctly with no LoadProjectionMatrix (the standard in-build
    /// overlay trick). Uses a cached material from
    /// Shader.Find("Hidden/Internal-Colored") (alpha blend, cull off, ZTest
    /// Always); a null shader logs one warning and turns the overlay off.
    /// Layers (all data pushed by SpectateSession every Tick):
    ///   markers  - crosshair at the RECORDED pot center + diamond at the
    ///              RECORDED hammer tip (exact file values, not the ghost's
    ///              rendered pose) + the derived arm-axis line between them,
    ///   bodies   - a small square at each Rigidbody2D of the ghost clone,
    ///   trails   - whole-replay pot polyline (+ dimmer hammer polyline),
    ///              decimated by the session, current pot position highlighted,
    ///   velocity - pot velocity vector scaled 0.25x of u/s with an arrowhead.
    /// Marker sizes scale with the orthographic zoom so they stay readable.
    /// Any draw exception disables the overlay (logged once); never throws
    /// into Unity's render loop.
    /// </summary>
    internal sealed class InspectorOverlay : MonoBehaviour
    {
        /// <summary>Velocity vector world length per unit of speed (u/s).</summary>
        public const float VelocityScale = 0.25f;

        // ---------- palette (inspector layers) ----------
        private static readonly Color PotColor = new Color(1f, 0.45f, 0.2f, 0.95f);
        private static readonly Color HammerColor = new Color(0.231f, 0.510f, 0.965f, 0.95f);
        private static readonly Color ArmColor = new Color(0.91f, 0.93f, 0.95f, 0.55f);
        private static readonly Color BodyColor = new Color(0.247f, 0.749f, 0.435f, 0.95f);
        private static readonly Color PotTrailColor = new Color(1f, 0.45f, 0.2f, 0.5f);
        private static readonly Color HammerTrailColor = new Color(0.231f, 0.510f, 0.965f, 0.28f);
        private static readonly Color HighlightColor = new Color(1f, 1f, 1f, 0.9f);
        private static readonly Color VelocityColor = new Color(1f, 0.85f, 0.2f, 0.95f);

        private static Material _mat;       // cached across instances (never destroyed)
        private static bool _shaderWarned;

        // ---------- data pushed by the session every Tick ----------
        public bool ShowMarkers;
        public bool ShowBodies;
        public bool ShowTrails;
        public bool ShowVelocity;
        /// <summary>False until the first frame data arrives; nothing frame-bound draws.</summary>
        public bool HasFrame;
        /// <summary>Recorded pot center of the current frame (exact file values).</summary>
        public Vector2 Pot;
        public float PotRotDeg;
        /// <summary>Recorded hammer tip of the current frame (exact file values).</summary>
        public Vector2 Hammer;
        /// <summary>Pot velocity at the current frame (central difference), u/s.</summary>
        public Vector2 Velocity;
        /// <summary>Whole-replay pot path, decimated by the session.</summary>
        public Vector2[] PotTrail;
        /// <summary>Whole-replay hammer path, decimated by the session.</summary>
        public Vector2[] HammerTrail;
        /// <summary>Ghost-clone Rigidbody2D world positions (bodies layer).</summary>
        public readonly List<Vector2> BodyPoints = new List<Vector2>(16);

        private Camera _cam;
        private bool _failed;

        private void Awake()
        {
            _cam = GetComponent<Camera>();
        }

        private void OnPostRender()
        {
            if (_failed)
                return;
            try
            {
                if (!EnsureMaterial())
                {
                    _failed = true;
                    return;
                }
                _mat.SetPass(0);
                GL.PushMatrix();
                float u = MarkerUnit();

                GL.Begin(GL.LINES);
                if (ShowTrails)
                {
                    DrawPolyline(PotTrail, PotTrailColor);
                    DrawPolyline(HammerTrail, HammerTrailColor);
                }
                if (HasFrame && ShowMarkers)
                {
                    // derived arm axis first, so the markers draw over it
                    DrawLine(Pot, Hammer, ArmColor);
                    DrawLine(Pot - new Vector2(u, 0f), Pot + new Vector2(u, 0f), PotColor);
                    DrawLine(Pot - new Vector2(0f, u), Pot + new Vector2(0f, u), PotColor);
                }
                if (HasFrame && ShowVelocity)
                    DrawVelocity(u);
                GL.End();

                GL.Begin(GL.QUADS);
                if (HasFrame && ShowTrails)
                    DrawSquare(Pot, u * 0.28f, HighlightColor); // current position on the trail
                if (HasFrame && ShowMarkers)
                    DrawDiamond(Hammer, u * 0.55f, HammerColor);
                if (ShowBodies)
                {
                    for (int i = 0; i < BodyPoints.Count; i++)
                        DrawSquare(BodyPoints[i], u * 0.22f, BodyColor);
                }
                GL.End();

                GL.PopMatrix();
            }
            catch (Exception ex)
            {
                _failed = true;
                if (NmslPlugin.Log != null)
                    NmslPlugin.Log.LogError("inspector overlay draw failed (overlay off): " + ex);
            }
        }

        // ---------- primitives (inside an open GL.Begin) ----------

        private static void DrawLine(Vector2 a, Vector2 b, Color c)
        {
            GL.Color(c);
            GL.Vertex3(a.x, a.y, 0f);
            GL.Vertex3(b.x, b.y, 0f);
        }

        private static void DrawPolyline(Vector2[] points, Color c)
        {
            if (points == null || points.Length < 2)
                return;
            GL.Color(c);
            for (int i = 1; i < points.Length; i++)
            {
                GL.Vertex3(points[i - 1].x, points[i - 1].y, 0f);
                GL.Vertex3(points[i].x, points[i].y, 0f);
            }
        }

        /// <summary>Axis-aligned filled square, half-size s.</summary>
        private static void DrawSquare(Vector2 c, float s, Color color)
        {
            GL.Color(color);
            GL.Vertex3(c.x - s, c.y - s, 0f);
            GL.Vertex3(c.x + s, c.y - s, 0f);
            GL.Vertex3(c.x + s, c.y + s, 0f);
            GL.Vertex3(c.x - s, c.y + s, 0f);
        }

        /// <summary>45-degree-rotated filled square (diamond), half-diagonal s.</summary>
        private static void DrawDiamond(Vector2 c, float s, Color color)
        {
            GL.Color(color);
            GL.Vertex3(c.x, c.y + s, 0f);
            GL.Vertex3(c.x + s, c.y, 0f);
            GL.Vertex3(c.x, c.y - s, 0f);
            GL.Vertex3(c.x - s, c.y, 0f);
        }

        /// <summary>Velocity vector from the pot (0.25x of u/s) with an arrowhead.</summary>
        private void DrawVelocity(float u)
        {
            float speed = Velocity.magnitude;
            if (speed < 0.01f)
                return;
            Vector2 end = Pot + Velocity * VelocityScale;
            DrawLine(Pot, end, VelocityColor);
            Vector2 dir = Velocity / speed;
            var left = new Vector2(-dir.y, dir.x);
            float head = Mathf.Min(u * 0.6f, speed * VelocityScale * 0.5f);
            DrawLine(end, end - dir * head + left * (head * 0.5f), VelocityColor);
            DrawLine(end, end - dir * head - left * (head * 0.5f), VelocityColor);
        }

        /// <summary>Marker half-size in world units, scaled with the ortho zoom.</summary>
        private float MarkerUnit()
        {
            if (_cam != null && _cam.orthographic)
                return Mathf.Clamp(_cam.orthographicSize * 0.045f, 0.12f, 2f);
            return 0.4f;
        }

        /// <summary>
        /// Cache the Hidden/Internal-Colored material (alpha blend, cull off,
        /// ZWrite off, ZTest Always). One warning + false when the shader is
        /// missing from the build.
        /// </summary>
        private static bool EnsureMaterial()
        {
            if (_mat != null)
                return true;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                if (!_shaderWarned)
                {
                    _shaderWarned = true;
                    if (NmslPlugin.Log != null)
                        NmslPlugin.Log.LogWarning(
                            "inspector overlay: Shader.Find(\"Hidden/Internal-Colored\") returned null; overlay disabled.");
                }
                return false;
            }
            _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mat.SetInt("_ZWrite", 0);
            _mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            return true;
        }
    }
}
