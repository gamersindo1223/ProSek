using System;
using UnityEngine;
using UTJ;
using Flag = Sekai.SekaiSpringBone.ColliderFlag;

namespace ProSek.Viewer
{
    // One constrained tip in world space. Keep the animation's twist, translations and
    // scale; publish only the swing needed to point the sampled bone at the solved tip.
    internal sealed class NativeSpringsSolver
    {
        internal sealed class Shape
        {
            public readonly Flag Group;
            readonly SpringSphereCollider _sphere;
            readonly SpringCapsuleCollider _capsule;
            readonly SpringPanelCollider _panel;
            Vector3 _start, _axis, _right, _up, _previousStart, _previousAxis;
            float _halfWidth, _halfHeight, _radius;
            bool _interpolate;

            public Shape(SpringSphereCollider sphere, Flag group) { _sphere = sphere; Group = group; }
            public Shape(SpringCapsuleCollider capsule, Flag group) { _capsule = capsule; Group = group; }
            public Shape(SpringPanelCollider panel) { _panel = panel; }

            public bool ReferencedBy(SpringBone bone) =>
                (_sphere && bone.sphereColliders != null && Array.IndexOf(bone.sphereColliders, _sphere) >= 0) ||
                (_capsule && bone.capsuleColliders != null && Array.IndexOf(bone.capsuleColliders, _capsule) >= 0) ||
                (_panel && bone.panelColliders != null && Array.IndexOf(bone.panelColliders, _panel) >= 0);

            // Cached once per actor sample, not per joint or iteration. UTJ capsules
            // extend from the transform origin along local Y, unlike Unity's centered one.
            public void Update()
            {
                _interpolate = _radius > 0f || _halfWidth > 0f;
                _previousStart = _start;
                _previousAxis = _axis;
                _radius = 0f;
                _halfWidth = 0f;
                Behaviour source = _panel ? (Behaviour)_panel : _sphere ? (Behaviour)_sphere : _capsule;
                if (!source || !source.isActiveAndEnabled) return;
                var linked = _panel ? _panel.linkedRenderer : _sphere ? _sphere.linkedRenderer : _capsule.linkedRenderer;
                if (linked && (!linked.enabled || !linked.gameObject.activeInHierarchy)) return;
                var t = source.transform;
                _start = t.position;
                if (_panel)
                {
                    // Viewer convention: a finite local XY panel, facing local +Z.
                    // Only explicit panel references participate, never name guesses.
                    _right = t.right;
                    _up = t.up;
                    _axis = t.forward;
                    _halfWidth = .5f * Mathf.Abs(_panel.width * t.lossyScale.x);
                    _halfHeight = .5f * Mathf.Abs(_panel.height * t.lossyScale.y);
                    return;
                }
                _axis = _capsule ? t.TransformVector(Vector3.up * _capsule.height) : Vector3.zero;
                _radius = (_sphere ? _sphere.radius : _capsule.radius) * Scale(t);
            }

            bool InsidePanel(Vector3 local) => Mathf.Abs(Vector3.Dot(local, _right)) <= _halfWidth &&
                Mathf.Abs(Vector3.Dot(local, _up)) <= _halfHeight;

            public bool Resolve(Vector3 origin, float length, float radius, ref Vector3 tip, out Vector3 normal, float t = 1f)
            {
                normal = Vector3.zero;
                // Sample moving obstacles on the same interval as the bone anchor.
                // A just-enabled collider has no usable history.
                bool blend = _interpolate && t < 1f;
                var position = blend ? Vector3.Lerp(_previousStart, _start, t) : _start;
                if (_halfWidth > 0f && _halfHeight > 0f)
                {
                    float depth = radius - Vector3.Dot(tip - position, _axis);
                    float distance = radius - Vector3.Dot(origin - position, _axis);
                    if (depth <= 0f || Mathf.Abs(distance) > length) return false;
                    // A link can cross the panel even when its endpoint is beyond an edge.
                    if (!InsidePanel(tip - position))
                    {
                        if (distance >= 0f) return false;
                        var contact = Vector3.Lerp(origin, tip, -distance / (depth - distance));
                        if (!InsidePanel(contact - position)) return false;
                    }
                    var tangent = Vector3.ProjectOnPlane(tip - origin, _axis);
                    if (tangent.sqrMagnitude < 1e-10f) tangent = _right;
                    tip = origin + _axis * distance + tangent.normalized * Mathf.Sqrt(Mathf.Max(0f, length * length - distance * distance));
                    normal = _axis;
                    return true;
                }
                if (!(_radius > 0f)) return false;
                radius += _radius;
                var axis = blend ? Vector3.Lerp(_previousAxis, _axis, t) : _axis;
                if (axis.sqrMagnitude < 1e-10f) return ProjectSphere(origin, length, position, radius, ref tip, out normal);

                // The barrel is a circle in the plane perpendicular to the capsule.
                // Preserve the axial travel when swinging clear of that circle. Use
                // the actual end sphere when the closest point lies beyond the barrel.
                float inverseLengthSq = 1f / axis.sqrMagnitude;
                float start = Vector3.Dot(origin - position, axis) * inverseLengthSq;
                var closest = position + axis * Mathf.Clamp01(start);
                float d2 = (closest - origin).sqrMagnitude;
                if (d2 >= (length + radius) * (length + radius)) return false;
                float travel = Vector3.Dot(tip - origin, axis) * inverseLengthSq;
                if (d2 < radius * radius)
                {
                    // No way to extricate a fixed base. Still allow the free tip to exit.
                    var atTip = position + axis * Mathf.Clamp01(start + travel);
                    return ProjectSphere(origin, length, atTip, radius, ref tip, out normal, axis, true);
                }
                var centre = position + axis * start - origin;
                var flat = tip - origin - axis * travel;
                float span2 = flat.sqrMagnitude;
                if (centre.sqrMagnitude < radius * radius || span2 < 1e-10f)
                    return ProjectSphere(origin, length, closest, radius, ref tip, out normal, axis);
                float u = start + travel * Mathf.Clamp01(Vector3.Dot(centre, flat) / span2);
                if (u < 0f || u > 1f)
                    return ProjectSphere(origin, length, u < 0f ? position : position + axis, radius, ref tip, out normal, axis);
                if (!ProjectSphere(Vector3.zero, Mathf.Sqrt(span2), centre, radius, ref flat, out normal, axis)) return false;
                tip = origin + axis * travel + flat;
                return true;
            }
        }

        public readonly bool Neck, ChainRoot;
        readonly Transform _node;
        readonly Transform[] _tips;
        readonly SpringBone _bone;
        readonly SpringManager _manager;
        readonly Shape[] _colliders;
        readonly float[] _limitLengths;
        readonly bool _fallback, _managed;
        Quaternion _animation, _written, _lastBasis, _swing = Quaternion.identity;
        Vector3 _tip, _velocity, _lastOrigin, _lastRest, _lastWind;
        double _remainder;
        int _rate;
        bool _published, _valid;

        public NativeSpringsSolver(Transform node, Transform[] tips, SpringBone bone, SpringManager manager,
            bool neck, bool chainRoot, Shape[] colliders)
        {
            _node = node;
            _tips = tips;
            _bone = bone;
            _manager = manager;
            _fallback = !bone;
            _managed = manager;
            Neck = neck;
            ChainRoot = chainRoot;
            _colliders = colliders;
            if (bone && bone.lengthLimitTargets != null && bone.lengthLimitTargets.Length > 0)
            {
                var tip = node.TransformPoint(TipOffset());
                float scale = Mathf.Max(1e-6f, Scale(node));
                _limitLengths = new float[bone.lengthLimitTargets.Length];
                for (int i = 0; i < _limitLengths.Length; ++i)
                {
                    var target = bone.lengthLimitTargets[i];
                    if (target) _limitLengths[i] = Vector3.Distance(tip, target.position) / scale;
                }
            }
        }

        Vector3 TipOffset()
        {
            var sum = Vector3.zero;
            int count = 0;
            foreach (var child in _tips)
            {
                if (!child || child.parent != _node) continue;
                var p = child.localPosition;
                if (p.sqrMagnitude < 1e-10f) continue;
                sum += p;
                ++count;
            }
            return count == 0 ? Vector3.zero : sum / count;
        }

        // Transform setters can renormalize or negate the same rotation when a
        // covering pose is released. Keep this much tighter than Quaternion.operator==.
        static bool SameRotation(Quaternion a, Quaternion b)
        {
            float sign = Quaternion.Dot(a, b) < 0f ? -1f : 1f;
            return Mathf.Abs(a.x - sign * b.x) < 1e-6f && Mathf.Abs(a.y - sign * b.y) < 1e-6f &&
                Mathf.Abs(a.z - sign * b.z) < 1e-6f && Mathf.Abs(a.w - sign * b.w) < 1e-6f;
        }

        public void Release(bool deferCovered)
        {
            if (!_published) return;
            // Another pose layer may have replaced our write since the last sample.
            if (_node && SameRotation(_node.localRotation, _written)) _node.localRotation = _animation;
            else if (deferCovered) return;
            _published = false;
        }

        public void Sample(bool reset, double dt, float speed, Vector3 wind, Vector3 overrides)
        {
            if (!_node || !_node.gameObject.activeInHierarchy || (!_fallback && (!_bone || !_bone.enabled)) ||
                (_managed && (!_manager || !_manager.isActiveAndEnabled || _manager.isPaused || _manager.dynamicRatio <= 0f)))
            {
                _valid = false;
                return;
            }
            var origin = _node.position;
            var offset = TipOffset();
            var rest = _node.TransformVector(offset);
            float length = rest.magnitude;
            if (!(length > 1e-5f) || !Finite(rest) || !Finite(origin)) { _valid = false; return; }
            // Read authored values and track overrides without modifying either one.
            float influence = overrides.z >= 0f ? overrides.z : _bone ? _bone.windInfluence : 0.55f;
            influence = Mathf.Clamp01(influence);
            var force = _bone ? _bone.springForce : Vector3.down * 0.55f;
            if (_manager) force += _manager.gravity;
            float ratio = _manager ? Mathf.Clamp01(_manager.dynamicRatio) : 1f;
            if (!Finite(force) || float.IsNaN(influence) || float.IsNaN(ratio)) { _valid = false; return; }
            int rate = _manager ? Mathf.Clamp(_manager.simulationFrameRate, 60, 120) : 60;
            _animation = _node.localRotation;
            if (reset || !_valid || (origin - _lastOrigin).sqrMagnitude > 0.36f)
            {
                _valid = true;
                _swing = Quaternion.identity;
                Rebase(origin, rest, wind, rate, origin + rest);
                return;
            }

            if (dt <= 0 || speed <= 0f || _rate != rate)
            {
                // A duplicate camera sample must not consume the fractional tick. When
                // frozen motion moves with the rig, rebase the *unblended* simulation:
                // feeding a partially blended rotation back in attenuates it on resume.
                if (_lastOrigin != origin || _lastRest != rest || !SameRotation(_lastBasis, _node.rotation) ||
                    speed <= 0f || _rate != rate)
                {
                    var localTip = _swing * Vector3.Scale(offset, _node.localScale);
                    var parent = _node.parent;
                    var worldTip = parent ? parent.TransformVector(_animation * localTip) : _animation * localTip;
                    Rebase(origin, rest, wind, rate, origin + worldTip);
                }
                _lastWind = wind;
                Publish(ratio);
                return;
            }

            float stiffness = overrides.x >= 0f ? overrides.x : _bone ? _bone.stiffnessForce : 220f;
            float drag = overrides.y >= 0f ? overrides.y : _bone ? _bone.dragForce : 0.24f;
            float scale = Scale(_node);
            float radius = Mathf.Max(0f, _bone ? _bone.radius : 0.004f) * scale;
            stiffness = Mathf.Clamp(stiffness, 0f, 5000f);
            drag = Mathf.Clamp01(drag);

            // Commit only whole simulation ticks. A shorter last step previews the
            // exact playhead without changing the next tick's position or velocity.
            // At most 30 committed ticks even on a very fast cue. No frame clock.
            double elapsed = Math.Min(.25, dt * speed);
            double tick = 1.0 / rate;
            double total = _remainder + elapsed;
            int steps = (int)(total * rate);
            float damping = Mathf.Pow(1f - drag, (float)tick * 60f);
            float previousLength = _lastRest.magnitude;
            for (int i = 1; i <= steps; ++i)
            {
                float t = (float)((i * tick - _remainder) / elapsed);
                var anchor = Vector3.Lerp(_lastOrigin, origin, t);
                var axis = Vector3.Lerp(_lastRest, rest, t);
                float size = Mathf.Lerp(previousLength, length, t);
                axis = (axis.sqrMagnitude < 1e-10f ? rest : axis).normalized * size;
                // Interpolate the field, not the authored influence: an explicit
                // zero must gate wind on every substep, including the first one.
                var acceleration = force + Vector3.Lerp(_lastWind, wind, t) * influence;
                Step(anchor, axis, size, scale, radius, (float)tick, damping, stiffness, acceleration, t);
            }
            _remainder = total - steps * tick;
            _lastOrigin = origin;
            _lastRest = rest;
            _lastBasis = _node.rotation;
            _lastWind = wind;
            var presented = _tip;
            if (_remainder > 1e-8)
            {
                var committed = _tip;
                var velocity = _velocity;
                float h = (float)_remainder;
                Step(origin, rest, length, scale, radius, h, Mathf.Pow(1f - drag, h * 60f), stiffness, force + wind * influence);
                presented = _tip;
                _tip = committed;
                _velocity = velocity;
            }
            if (!Finite(presented) || !Finite(_velocity)) { _valid = false; return; }
            var target = presented - origin;
            // Solve in parent space so an inherited non-uniform scale doesn't
            // skew the direction a second time when publishing the swing.
            if (_node.parent) target = _node.parent.InverseTransformVector(target);
            if (!Finite(target) || target.sqrMagnitude < 1e-12f) { _valid = false; return; }
            _swing = Quaternion.FromToRotation(Vector3.Scale(offset, _node.localScale), Quaternion.Inverse(_animation) * target);
            Publish(ratio);
        }

        void Rebase(Vector3 origin, Vector3 rest, Vector3 wind, int rate, Vector3 tip)
        {
            _tip = tip;
            _velocity = Vector3.zero;
            _lastOrigin = origin;
            _lastRest = rest;
            _lastBasis = _node.rotation;
            _lastWind = wind;
            _rate = rate;
            _remainder = 0;
        }

        void Step(Vector3 anchor, Vector3 axis, float length, float scale, float radius, float h,
            float damping, float stiffness, Vector3 force, float t = 1f)
        {
            var previous = _tip;
            _velocity = damping * _velocity + ((anchor + axis - previous) * stiffness + force) * h;
            _tip = previous + _velocity * h;
            Constrain(anchor, axis, length, scale, radius, h, t, out var normal, out var beforeContact);
            // The positional push-out is not a launch impulse. Bounce and friction
            // act on the incoming, length-constrained motion, not on penetration / h.
            _velocity = (beforeContact - previous) / h;
            if (normal.sqrMagnitude > 1e-8f)
            {
                normal.Normalize();
                float vn = Vector3.Dot(_velocity, normal);
                float bounce = _manager ? Mathf.Clamp01(_manager.bounce) : 0f;
                float friction = _manager ? Mathf.Clamp01(_manager.friction) : 0.2f;
                _velocity = (_velocity - normal * vn) * (1f - friction) + normal * (vn < 0f ? -bounce * vn : vn);
            }
            _velocity = Vector3.ClampMagnitude(_velocity, Mathf.Max(2f, length * 60f));
        }

        void Publish(float ratio)
        {
            _node.localRotation = _animation * Quaternion.Slerp(Quaternion.identity, _swing, ratio);
            _written = _node.localRotation;
            _published = true;
        }

        void Constrain(Vector3 origin, Vector3 rest, float length, float scale, float radius, float h, float t,
            out Vector3 normal, out Vector3 beforeContact)
        {
            if (_limitLengths != null && (!_manager || _manager.enableLengthLimits) && _bone.lengthLimitTargets != null)
            {
                // Cross-links on cloth limit separation. Never move the target itself.
                int n = Math.Min(_limitLengths.Length, _bone.lengthLimitTargets.Length);
                for (int i = 0; i < n; ++i)
                {
                    var target = _bone.lengthLimitTargets[i];
                    if (!target || _limitLengths[i] <= 0f) continue;
                    var p = target.position;
                    var limited = p + Vector3.ClampMagnitude(_tip - p, _limitLengths[i] * scale);
                    float k = _bone.SpringConstant;
                    _tip = Vector3.Lerp(_tip, limited, k > 0f ? 1f - Mathf.Exp(-k * h) : 1f);
                }
            }
            var direction = _tip - origin;
            direction = direction.sqrMagnitude > 1e-10f ? direction.normalized * length : rest;
            if (_fallback)
                direction = Vector3.RotateTowards(rest, direction, 35f * Mathf.Deg2Rad, 0f);
            else if (!_manager || _manager.enableAngleLimits)
            {
                var pivot = _bone.pivotNode ? _bone.pivotNode : _node;
                direction = Limit(direction, rest, pivot.up, _bone.yAngleLimits, _bone.angularStiffness, h);
                direction = Limit(direction, rest, pivot.forward, _bone.zAngleLimits, _bone.angularStiffness, h);
            }
            _tip = origin + direction;
            beforeContact = _tip;
            normal = Vector3.zero;
            if (!_manager || _manager.enableCollision)
            {
                // A capsule's nearest point can change after projection. Re-evaluate
                // it and overlapping shapes once; each projection preserves length.
                for (int pass = 0; pass < 2; ++pass)
                {
                    bool hit = false;
                    foreach (var shape in _colliders)
                    {
                        if (!shape.Resolve(origin, length, radius, ref _tip, out var n, t)) continue;
                        normal += n;
                        hit = true;
                    }
                    if (!hit) break;
                }
            }
            if (_manager && _manager.collideWithGround && _tip.y < _manager.groundHeight + radius)
            {
                float y = Mathf.Clamp(_manager.groundHeight + radius - origin.y, -length, length);
                var planar = Vector3.ProjectOnPlane(_tip - origin, Vector3.up);
                if (planar.sqrMagnitude < 1e-10f) planar = Vector3.right;
                _tip = origin + Vector3.up * y + planar.normalized * Mathf.Sqrt(Mathf.Max(0f, length * length - y * y));
                normal += Vector3.up;
            }
        }

        static Vector3 Limit(Vector3 value, Vector3 rest, Vector3 axis, AngleLimits limits, float stiffness, float h)
        {
            if (limits == null || !limits.active) return value;
            var from = Vector3.ProjectOnPlane(rest, axis);
            var to = Vector3.ProjectOnPlane(value, axis);
            if (from.sqrMagnitude < 1e-10f || to.sqrMagnitude < 1e-10f) return value;
            float angle = Vector3.SignedAngle(from, to, axis);
            float correction = Mathf.Clamp(angle, limits.min, limits.max) - angle;
            if (stiffness > 0f) correction *= 1f - Mathf.Exp(-stiffness * h);
            return Quaternion.AngleAxis(correction, axis) * value;
        }

        // Project the whole link onto the tangent cone, not just its endpoint.
        // For links too short to reach tangency, use the sphere intersection circle.
        static bool ProjectSphere(Vector3 origin, float length, Vector3 centre, float radius,
            ref Vector3 tip, out Vector3 normal, Vector3 capsuleAxis = default, bool tipOnly = false)
        {
            normal = Vector3.zero;
            var axis = centre - origin;
            var link = tip - origin;
            float d2 = axis.sqrMagnitude, r2 = radius * radius;
            if (d2 < 1e-12f || d2 >= (length + radius) * (length + radius)) return false;
            // An embedded anchor cannot move; don't flip an enclosed link trying
            // to meet an impossible constraint, but still resolve a reachable tip.
            tipOnly |= d2 < r2;
            float t = tipOnly ? 1f : Mathf.Clamp01(Vector3.Dot(axis, link) / (length * length));
            if ((link * t - axis).sqrMagnitude >= r2) return false;
            float d = Mathf.Sqrt(d2);
            if (d + length < radius) return false;
            axis /= d;
            var radial = Vector3.ProjectOnPlane(link, axis);
            if (radial.sqrMagnitude < 1e-10f) radial = Vector3.Cross(axis, capsuleAxis);
            if (radial.sqrMagnitude < 1e-10f)
                radial = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right);
            radial.Normalize();
            if (!tipOnly && d2 - r2 <= length * length)
            {
                float cos = Mathf.Sqrt(Mathf.Max(0f, d2 - r2)) / d;
                float sin = radius / d;
                tip = origin + (axis * cos + radial * sin) * length;
                normal = radial * cos - axis * sin;
            }
            else
            {
                float x = Mathf.Clamp((length * length + d2 - r2) / (2f * d), -length, length);
                tip = origin + axis * x + radial * Mathf.Sqrt(Mathf.Max(0f, length * length - x * x));
                normal = (tip - centre).normalized;
            }
            return true;
        }

        static float Scale(Transform t)
        {
            var s = t.lossyScale;
            return Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
        }

        internal static bool Finite(Vector3 value) => !float.IsNaN(value.sqrMagnitude) && !float.IsInfinity(value.sqrMagnitude);

#if UNITY_EDITOR
        internal static void TestCollision()
        {
            var centre = Vector3.right;
            var tip = centre;
            if (!ProjectSphere(Vector3.zero, 1f, centre, 0.3f, ref tip, out _) ||
                Mathf.Abs(tip.magnitude - 1f) > 1e-5f || Vector3.Distance(tip, centre) < 0.29999f)
                throw new InvalidOperationException("Native springs: collision violated non-penetration or length");
            var go = new GameObject("Panel fixture") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var panel = go.AddComponent<SpringPanelCollider>();
                panel.width = panel.height = 2;
                var bone = go.AddComponent<SpringBone>();
                var shape = new Shape(panel);
                if (shape.ReferencedBy(bone)) throw new InvalidOperationException("Unreferenced panel");
                bone.panelColliders = new[] { panel };
                shape.Update();
                var root = Vector3.forward * .5f;
                tip = root - Vector3.forward;
                if (!shape.ReferencedBy(bone) || !shape.Resolve(root, 1f, .05f, ref tip, out var normal) ||
                    normal != Vector3.forward || !Mathf.Approximately(tip.z, .05f) || !Mathf.Approximately((tip - root).magnitude, 1f))
                    throw new InvalidOperationException("Native springs: panel response");
                tip = root - Vector3.forward + Vector3.right * 2f;
                if (shape.Resolve(root + Vector3.right * 2f, 1f, .05f, ref tip, out _))
                    throw new InvalidOperationException("Native springs: panel extents");
                tip = root - Vector3.forward + Vector3.right * 1.5f;
                float length = (tip - root).magnitude;
                if (!shape.Resolve(root, length, .05f, ref tip, out _) || Mathf.Abs(tip.z - .05f) > 1e-5f ||
                    Mathf.Abs((tip - root).magnitude - length) > 1e-5f)
                    throw new InvalidOperationException("Native springs: link crossed panel with tip outside extents");

                var capsule = go.AddComponent<SpringCapsuleCollider>();
                capsule.height = 2f;
                capsule.radius = .2f;
                shape = new Shape(capsule, 0);
                shape.Update();
                root = new Vector3(-1f, .25f, 0f);
                tip = new Vector3(1f, 1.25f, 0f);
                if (!shape.Resolve(root, Mathf.Sqrt(5f), .05f, ref tip, out normal))
                    throw new InvalidOperationException("Native springs: missed oblique capsule shaft");
                var flat = Vector3.ProjectOnPlane(tip - root, Vector3.up);
                var nearest = Vector3.left + Vector3.Project(Vector3.right, flat);
                if (Mathf.Abs((tip - root).magnitude - Mathf.Sqrt(5f)) > 1e-5f || Mathf.Abs(tip.y - 1.25f) > 1e-5f ||
                    Mathf.Abs(nearest.magnitude - .25f) > 1e-5f || Vector3.Dot(nearest.normalized, normal) < .9999f)
                    throw new InvalidOperationException("Native springs: capsule contact direction or length");
                root = Vector3.left + 2.1f * Vector3.up;
                tip = root + 2f * Vector3.right;
                if (!shape.Resolve(root, 2f, .05f, ref tip, out _) || Mathf.Abs((tip - root).magnitude - 2f) > 1e-5f ||
                    Vector3.Cross(tip - root, Vector3.up * 2f - root).magnitude / 2f < .24999f)
                    throw new InvalidOperationException("Native springs: capsule end contact");
                capsule.height = 0f;
                shape.Update();
                tip = Vector3.right;
                if (!shape.Resolve(Vector3.left, 2f, .05f, ref tip, out _) ||
                    Vector3.Cross(tip - Vector3.left, Vector3.right).magnitude / 2f < .24999f)
                    throw new InvalidOperationException("Native springs: zero-height capsule");
                go.transform.position = Vector3.forward;
                shape.Update();
                go.transform.position = Vector3.back;
                shape.Update();
                tip = Vector3.right;
                if (shape.Resolve(Vector3.left, 2f, 0f, ref tip, out _) ||
                    !shape.Resolve(Vector3.left, 2f, 0f, ref tip, out _, .5f))
                    throw new InvalidOperationException("Native springs: moving collider not sampled at tick time");
                capsule.enabled = false;
                go.transform.position = Vector3.zero;
                shape.Update();
                tip = Vector3.right;
                if (shape.Resolve(Vector3.left, 2f, .05f, ref tip, out _) ||
                    ProjectSphere(Vector3.zero, 1f, .5f * Vector3.right, 2f, ref tip, out _) || tip != Vector3.right)
                    throw new InvalidOperationException("Native springs: disabled or fully enclosing collider moved link");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
#endif
    }
}
