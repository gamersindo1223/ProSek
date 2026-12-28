using System;
using UnityEngine;

namespace Gallop
{
    public enum CharacterSpringWindPart { Head = 0, Body = 1, Tail = 2 }

    [Serializable]
    public sealed class CySpringWindParam
    {
        public const int NativePartCount = 3;
        [SerializeField] private bool _isEnableVertical;
        [SerializeField] private bool _isEnableHorizontal;
        [SerializeField] private float _verticalCycle;
        [SerializeField] private float _horizontalCycle;
        [SerializeField] private float _verticalAngleWidth;
        [SerializeField] private float _horizontalAngleWidth;
        [SerializeField] private int _partsMask = int.MaxValue;
        [SerializeField] private float[] _powerScaleArray = { 1f, 1f, 1f };
        [SerializeField] private Vector3 _direction;
        [SerializeField] private Vector3 _right;
        [SerializeField] private bool _isLocalDirection;

        public bool IsEnableVertical { get => _isEnableVertical; set => _isEnableVertical = value; }
        public bool IsEnableHorizontal { get => _isEnableHorizontal; set => _isEnableHorizontal = value; }
        public float VerticalCycle { get => _verticalCycle; set => _verticalCycle = value; }
        public float HorizontalCycle { get => _horizontalCycle; set => _horizontalCycle = value; }
        public float VerticalAngleWidth { get => _verticalAngleWidth; set => _verticalAngleWidth = value; }
        public float HorizontalAngleWidth { get => _horizontalAngleWidth; set => _horizontalAngleWidth = value; }
        public int PartsMask { get => _partsMask; set => _partsMask = value; }
        public float[] PowerScaleArray { get => _powerScaleArray; set => _powerScaleArray = value; }
        public Vector3 Direction
        {
            get => _direction;
            set
            {
                _direction = value;
                _right = Vector3.Cross(Vector3.up, value);
            }
        }
        public Vector3 Right { get => _right; set => _right = value; }
        public bool IsLocalDirection { get => _isLocalDirection; set => _isLocalDirection = value; }

        public static void Validate(CySpringWindParam param)
        {
            if (param == null) throw new ArgumentNullException(nameof(param));
            if (param._powerScaleArray == null || param._powerScaleArray.Length != NativePartCount)
                param._powerScaleArray = new[] { 1f, 1f, 1f };
        }
    }

    public static class CharacterSpringWindInput
    {
        private const float HorizontalRate = 0.005f;
        private const float VerticalRate = 0.015f;

        public static float RootPhase(int authoredIndex, int authoredCount)
        {
            if (authoredIndex < 0 || authoredIndex >= authoredCount)
                throw new ArgumentOutOfRangeException(nameof(authoredIndex));
            return ((float)authoredIndex / authoredCount) * Mathf.PI * 0.5f;
        }

        internal static Vector3 EvaluateNative(CySpringWindParam param, CharacterSpringWindPart part,
            Quaternion localRotation, float time, float phase, bool vertical, bool horizontal, float centerAngle)
        {
            CySpringWindParam.Validate(param);
            if ((param.PartsMask & (1 << (int)part)) == 0) return Vector3.zero;
            Vector3 direction = param.Direction;
            Vector3 right = param.Right;
            if (param.IsLocalDirection)
            {
                direction = localRotation * direction;
                right = Vector3.Cross(Vector3.up, direction);
            }
            if (direction.Equals(Vector3.zero)) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            if ((param.IsEnableVertical || vertical) && Mathf.Abs(param.VerticalCycle) > 1e-6f)
            {
                float t = Mathf.Sin(time * (2f * Mathf.PI) / param.VerticalCycle + phase) * .5f + .5f;
                sum += Vector3.Lerp(Quaternion.AngleAxis(-centerAngle + param.VerticalAngleWidth * .5f, right) * direction,
                    Quaternion.AngleAxis(-centerAngle - param.VerticalAngleWidth * .5f, right) * direction, t);
            }
            if ((param.IsEnableHorizontal || horizontal) && Mathf.Abs(param.HorizontalCycle) > 1e-6f)
            {
                float t = Mathf.Sin(time * (2f * Mathf.PI) / param.HorizontalCycle + phase) * .5f + .5f;
                sum += Vector3.Lerp(Quaternion.AngleAxis(param.HorizontalAngleWidth * .5f, Vector3.up) * direction,
                    Quaternion.AngleAxis(-param.HorizontalAngleWidth * .5f, Vector3.up) * direction, t);
            }
            Vector3 unit = sum.normalized;
            Vector3 planar = new Vector3(unit.x, 0f, unit.z).normalized;
            float power = param.PowerScaleArray[(int)part];
            return new Vector3(planar.x * HorizontalRate * power, unit.y * VerticalRate * power, planar.z * HorizontalRate * power);
        }
    }

    public sealed class NativeSpringWindState
    {
        private readonly CySpringWindParam _movement = new CySpringWindParam();
        private readonly CySpringWindParam _additive = new CySpringWindParam();
        private Vector3 _previousPosition, _previousHip;
        private Quaternion _previousRotation = Quaternion.identity;
        private bool _hasPosture;
        public bool HasWind { get; set; } = true;
        public float WindTime { get; private set; }
        public float WindPowerRate { get; set; }
        public float AdditionalWindTimeScale { get; set; } = 1f;
        public float PowerScale { get; set; } = 1f;
        public bool DummyWindEnabled { get; set; }
        public Vector3 DummyWindDirection { get; set; }
        public float HipMoveDistance { get; private set; }
        private Vector3 _runDirection;

        public void ResetTimeline() { WindTime = 0f; _hasPosture = false; }

        public void RebasePosture(Transform root, Transform hip)
        {
            _previousPosition = root.position;
            _previousRotation = root.rotation;
            _previousHip = hip != null ? hip.position : root.position;
            _hasPosture = true;
            _runDirection = Vector3.zero;
            HipMoveDistance = 0f;
        }

        public void Gather(Transform root, Transform hip, bool reset)
        {
            if (!_hasPosture || reset) RebasePosture(root, hip);
            _runDirection = (_previousRotation * root.InverseTransformDirection(root.position - _previousPosition)).normalized;
            if (DummyWindEnabled) _runDirection = DummyWindDirection.normalized;
            Vector3 hipPosition = hip != null ? hip.position : root.position;
            HipMoveDistance = Vector3.Distance(hipPosition, _previousHip);
            _previousPosition = root.position;
            _previousRotation = root.rotation;
            _previousHip = hipPosition;
        }

        public Vector3 Evaluate(CySpringDataContainer source, CySpringDataContainer main,
            CharacterSpringWindPart part, Quaternion localRotation, float phase, bool additive)
        {
            if (!HasWind) return Vector3.zero;
            main = main != null ? main : source;
            bool useAdd = additive && (source.enableVerticalWind || source.enableHorizontalWind);
            CySpringWindParam payload = useAdd ? _additive : _movement;
            var data = useAdd ? source : main;
            float centerAngle = ConfigureMovement(payload, data, part, _runDirection, WindPowerRate, PowerScale);
            return CharacterSpringWindInput.EvaluateNative(payload, part, localRotation, WindTime, phase,
                main.enableVerticalWind, main.enableHorizontalWind, centerAngle);
        }

        private static float ConfigureMovement(CySpringWindParam payload, CySpringDataContainer data,
            CharacterSpringWindPart part, Vector3 runDirection, float strength, float powerScale)
        {
            payload.IsEnableVertical = true;
            payload.IsEnableHorizontal = true;
            payload.IsLocalDirection = false;
            payload.PartsMask = int.MaxValue;
            payload.Direction = -runDirection;
            payload.VerticalCycle = Mathf.Lerp(data.verticalCycleSlow, data.verticalCycleFast, strength);
            payload.HorizontalCycle = Mathf.Lerp(data.horizontalCycleSlow, data.horizontalCycleFast, strength);
            payload.VerticalAngleWidth = Mathf.Lerp(data.verticalAngleWidthSlow, data.verticalAngleWidthFast, strength);
            payload.HorizontalAngleWidth = Mathf.Lerp(data.horizontalAngleWidthSlow, data.horizontalAngleWidthFast, strength);
            for (int i = 0; i < payload.PowerScaleArray.Length; ++i) payload.PowerScaleArray[i] = i == (int)part ? powerScale : 1f;
            return Mathf.Lerp(data.centerWindAngleSlow, data.centerWindAngleFast, strength);
        }

        public void Advance(float deltaTime) { WindTime += deltaTime * AdditionalWindTimeScale; }
    }
}
