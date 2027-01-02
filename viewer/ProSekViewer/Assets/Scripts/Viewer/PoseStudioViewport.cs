using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        static readonly Color Cyan = new(0.45f, 0.92f, 1f);
        static readonly Color Ink = new(0.07f, 0.09f, 0.14f, 0.94f);
        static readonly Color[] AxisColors = { new(1f, 0.51f, 0.49f), new(0.56f, 1f, 0.7f), new(0.5f, 0.76f, 1f) };
        // Screen-space radial handles stay usable even looking straight down a joint axis.
        static readonly Vector2[] Handles = { new(1, 0), new(0, -1), new(-0.7071f, 0.7071f) };
        static readonly string[] AxisNames = { "X", "Y", "Z" };
        const float Radius = 46f;
        Camera _viewCamera;
        Layer _dragLayer;
        Pose _dragStart;
        int _dragControl, _axis;
        Vector2 _down;
        Vector3 _dx, _dy;
        bool _dragged;

        // The host polls in Update, before IMGUI sees MouseDown. Reserve left-drag
        // while this mode is visible, but only consume events hitting actual handles.
        internal bool ViewportEditing => _dragLayer != null || (_open && _overlay && _tab == 1 && _owner &&
            _actorIndex < _owner.Dancers.Count && _owner.Dancers[_actorIndex] && _owner.Dancers[_actorIndex].activeInHierarchy);

        static bool Project(Camera camera, Rect viewport, Vector3 point, out Vector2 gui)
        {
            Vector3 p = camera.WorldToScreenPoint(point);
            gui = new Vector2(p.x, Screen.height - p.y);
            return p.z >= camera.nearClipPlane && p.z <= camera.farClipPlane && viewport.Contains(gui);
        }

        static Bone Pick(Layer layer, Camera camera, Rect viewport, Vector2 mouse, bool all)
        {
            Bone hit = null;
            float best = 100f;
            foreach (var b in layer.Bones)
            {
                b.Projected = (all || b.Body || b == layer.Hip || b == layer.MotionRoot || b == layer.Head ||
                    (layer.Limbs.Count == 0 && (b.Skinned || layer.Hip == null)) || layer.Selected.Contains(b)) &&
                    b.Bound && b.Node.gameObject.activeInHierarchy && Project(camera, viewport, b.Node.position, out b.ScreenPoint);
                if (!b.Projected) continue;
                float d = (mouse - b.ScreenPoint).sqrMagnitude;
                if (d < best) { best = d; hit = b; }
            }
            return hit;
        }

        internal void DrawViewport(Camera camera, Rect viewport)
        {
            if (camera != _viewCamera && _dragLayer != null) EndDrag(false);
            _viewCamera = camera;
            int id = GUIUtility.GetControlID(0x50534B, FocusType.Passive);
            var e = Event.current;
            if (_dragLayer != null && (GUIUtility.hotControl != _dragControl || !Application.isFocused ||
                !_dragLayer.Alive || !_dragLayer.Actor.gameObject.activeInHierarchy || !camera || !GUI.enabled ||
                !_open || !_overlay || _tab != 1 || viewport.width <= 0 || viewport.height <= 0 ||
                (e.type == EventType.Layout && !Input.GetMouseButton(0) && !Input.GetMouseButtonUp(0)))) EndDrag(false);
            if (_dragLayer != null)
            {
                if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
                {
                    EndDrag(false);
                    e.Use();
                    return;
                }
                if (e.rawType == EventType.MouseUp && e.button == 0)
                {
                    EndDrag(true);
                    if (e.type != EventType.Used) e.Use();
                    return;
                }
                if (e.type == EventType.MouseDrag && e.button == 0)
                {
                    Drag(e.mousePosition - _down);
                    e.Use();
                    return;
                }
            }
            if (!camera || !GUI.enabled || !ViewportEditing || viewport.width <= 0f || viewport.height <= 0f) return;
            bool paint = e.type == EventType.Repaint;
            if (!paint && (e.type != EventType.MouseDown || e.button != 0 || e.alt || GUIUtility.hotControl != 0 ||
                !viewport.Contains(e.mousePosition))) return;
            var layer = ForActor(_owner.Dancers[_actorIndex].transform);
            var hit = Pick(layer, camera, viewport, e.mousePosition, _allBones);
            if (paint)
            {
                DrawSkeleton(layer, viewport, hit);
                return;
            }
            var active = layer.Selection;
            int axis = -1;
            if (active != null && active.Projected)
            {
                Vector2 local = e.mousePosition - active.ScreenPoint;
                for (int i = 0; i < 3; i++)
                    if ((local - Handles[i] * Radius).sqrMagnitude <= 144f) { axis = i; break; }
            }
            if (axis < 0 && hit == null) return;
            if (axis < 0)
            {
                bool extend = ExtendSelection(layer, e);
                if (extend || !layer.Selected.Contains(hit)) layer.Select(hit, extend);
                else if (active != hit) { layer.Selected.Remove(hit); layer.Selected.Add(hit); }
                if (extend) { e.Use(); return; }
            }
            if (layer.Enabled)
            {
                _dragControl = GUIUtility.hotControl = id;
                _dragLayer = layer;
                _axis = axis;
                _down = e.mousePosition;
                _dragged = false;
                // Freeze the drag plane at the selected depth. Use pixel basis vectors
                // so both perspective and orthographic cameras work at any zoom.
                var origin = camera.WorldToScreenPoint(layer.Selection.Node.position);
                _dx = camera.ScreenToWorldPoint(origin + Vector3.right) - camera.ScreenToWorldPoint(origin);
                _dy = camera.ScreenToWorldPoint(origin + Vector3.down) - camera.ScreenToWorldPoint(origin);
            }
            e.Use();
        }

        void Drag(Vector2 delta)
        {
            var l = _dragLayer;
            if (!_dragged && delta.sqrMagnitude < 9f) return;
            if (!_dragged) { _dragStart = l.Data.Copy(); _dragged = true; }
            if (l.Fine) delta *= 0.1f;
            float distance = _axis >= 0 ? Vector2.Dot(delta, Handles[_axis]) : delta.x - delta.y;
            foreach (var b in l.Selected)
            {
                if (!b.Bound) continue;
                Vector3 change = Vector3.zero;
                if (_axis >= 0)
                    change[_axis] = distance * (_tool == Tool.Move ? b.Span / 100f : _tool == Tool.Scale ? 0.01f : 0.5f);
                else if (_tool == Tool.Move) change = b.ParentNode.InverseTransformVector(_dx * delta.x + _dy * delta.y);
                else if (_tool == Tool.Scale) change = Vector3.one * (distance * 0.01f);
                else change = new Vector3(delta.y, delta.x, 0f) * 0.5f;
                l.Adjust(b, _dragStart, _tool, change);
            }
        }

        void EndDrag(bool commit)
        {
            if (_dragLayer == null) return;
            if (_dragged)
            {
                if (commit) _dragLayer.Remember(_dragStart);
                else { _dragLayer.Data = _dragStart; _dragLayer.Dirty = true; }
            }
            if (_dragControl != 0 && GUIUtility.hotControl == _dragControl) GUIUtility.hotControl = 0;
            _dragLayer = null;
            _dragStart = null;
            _dragControl = 0;
            _dragged = false;
        }

        static void Mark(Vector2 p, float size, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(new Rect(p.x - size / 2, p.y - size / 2, size, size), Texture2D.whiteTexture);
        }

        static void Line(Vector2 a, Vector2 b, Color color, float width)
        {
            Vector2 v = b - a;
            if (v.sqrMagnitude < 1f) return;
            var matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg, a);
            GUI.color = color;
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, v.magnitude, width), Texture2D.whiteTexture);
            GUI.matrix = matrix;
        }

        static void DrawSkeleton(Layer layer, Rect viewport, Bone hover)
        {
            Color color = GUI.color;
            var matrix = GUI.matrix;
            GUI.BeginGroup(viewport);
            try
            {
                foreach (var b in layer.Bones)
                {
                    if (!b.Projected) continue;
                    var p = b.Parent;
                    while (p != null && !p.Projected) p = p.Parent;
                    if (p == null) continue;
                    Vector2 a = p.ScreenPoint - viewport.position, c = b.ScreenPoint - viewport.position;
                    Line(a, c, Ink, 3f);
                    Line(a, c, Cyan, 1.5f);
                }
                foreach (var b in layer.Bones)
                {
                    if (!b.Projected) continue;
                    Vector2 p = b.ScreenPoint - viewport.position;
                    bool selected = layer.Selected.Contains(b);
                    Mark(p, selected ? 14f : 9f, Ink);
                    Mark(p, selected ? 10f : 5f, selected || hover == b ? Color.white : Cyan);
                    if (selected) Mark(p, 5f, Ink);
                }
                if (layer.Enabled && layer.Selection != null && layer.Selection.Projected)
                {
                    Vector2 center = layer.Selection.ScreenPoint - viewport.position;
                    for (int i = 0; i < 3; ++i)
                    {
                        var point = center + Handles[i] * Radius;
                        Line(center + Handles[i] * 8f, point, AxisColors[i], 2f);
                        Mark(point, 22f, AxisColors[i]);
                        Mark(point, 18f, Ink);
                        GUI.color = Color.white;
                        GUI.Label(new Rect(point.x - 6f, point.y - 10f, 16f, 20f), AxisNames[i]);
                    }
                }
            }
            finally
            {
                GUI.color = color;
                GUI.matrix = matrix;
                GUI.EndGroup();
            }
        }
    }
}
