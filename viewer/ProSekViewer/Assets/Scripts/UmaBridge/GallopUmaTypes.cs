using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

// Minimal serialized data types matching assembly `umamusume` in Uma AssetBundles so
// AssetHolder, FaceDrivenKeyTarget (lip sync / blink), and CySpringDataContainer (hair/tail/cloth
// chains) deserialize natively at runtime with zero game logic or key literals.

[Serializable]
public class StringObjectPair
{
    public string Key;
    public Object Value;
}

[Serializable]
public class StringValuePair
{
    public string Key;
    public float Value;
}

[Serializable]
public class AssetTable
{
    public List<StringObjectPair> list;

    public Object this[string key]
    {
        get
        {
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && string.Equals(list[i].Key, key, StringComparison.Ordinal))
                    return list[i].Value;
            return null;
        }
    }
}

[Serializable]
public class AssetTableValue
{
    public List<StringValuePair> list;

    public float this[string key]
    {
        get
        {
            if (list == null) return -1f;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && string.Equals(list[i].Key, key, StringComparison.Ordinal))
                    return list[i].Value;
            return -1f;
        }
    }
}

[Serializable]
public class TrsArray
{
    public string _path;
    public bool _isValidScaleTransform;
    public Vector3 _position;
    public Vector3 _scale;
    public Vector3 _rotation;
    public bool IsOverrideTarget;
}

[Serializable]
public class FaceGroupInfo
{
    public List<TrsArray> _trsArray;
}

[Serializable]
public class EyeTarget
{
    public List<FaceGroupInfo> _faceGroupInfo;
}

[Serializable]
public class EyebrowTarget
{
    public List<FaceGroupInfo> _faceGroupInfo;
}

[Serializable]
public class MouthTarget
{
    public List<FaceGroupInfo> _faceGroupInfo;
}

[Serializable]
public class TargetInfomation
{
    public List<FaceGroupInfo> _faceGroupInfo;
}

[Serializable]
public class CySpringCollisionData
{
    public enum CollisionType
    {
        Sphere = 0,
        None = 1,
        Capsule = 2,
        Plane = 3
    }

    public string _collisionName;
    public string _targetObjectName;
    public bool _isOtherTarget;
    public Vector3 _offset;
    public Vector3 _offset2;
    public float _radius;
    public float _distance;
    public Vector3 _normal;
    public CollisionType _type;
    public bool _isInner;
}

[Serializable]
public class CySpringParamDataChildElement
{
    public string _boneName;
    public float _stiffnessForce = 0.0001f;
    public float _dragForce = 0.05f;
    public Vector3 _springForce;
    public float _collisionRadius = 0.01f;
    public bool _needEnvCollision;
    public List<string> _collisionNameList = new List<string>();
    public float _gravity;
    public int _capability;
    public int _capsGroupIndex;
    public float _verticalWindRateSlow;
    public float _horizontalWindRateSlow;
    public float _verticalWindRateFast;
    public float _horizontalWindRateFast;
    public bool _isLimit;
    public Vector3 _limitAngleMin;
    public Vector3 _limitAngleMax;
    public float MoveSpringApplyRate;
}

[Serializable]
public class CySpringParamDataElement
{
    public string _boneName;
    public float _stiffnessForce = 0.0001f;
    public float _dragForce = 0.05f;
    public Vector3 _springForce;
    public float _collisionRadius = 0.01f;
    public bool _needEnvCollision;
    public List<string> _collisionNameList = new List<string>();
    public List<CySpringParamDataChildElement> _childElements = new List<CySpringParamDataChildElement>();
    public float _gravity;
    public int _capability;
    public int _capsGroupIndex;
    public bool _isLimit;
    public Vector3 _limitAngleMin;
    public Vector3 _limitAngleMax;
    public float MoveSpringApplyRate;
    public bool _needSimulateEndBone;
    public float _verticalWindRateSlow;
    public float _horizontalWindRateSlow;
    public float _verticalWindRateFast;
    public float _horizontalWindRateFast;
}

[Serializable]
public class ConnectedBoneData
{
    public string Bone1;
    public string Bone2;
    public float Intensity;
    public bool IsFold;
}

namespace Gallop
{
    public class DrivenKeyTarget : ScriptableObject
    {
        public List<TargetInfomation> _targetFaces;
    }

    public class CySpringDataContainer : MonoBehaviour
    {
        public List<CySpringCollisionData> collisionParam;
        public List<CySpringParamDataElement> springParam;
        public List<ConnectedBoneData> ConnectedBoneList;
        public bool enableVerticalWind;
        public bool enableHorizontalWind;
        public float centerWindAngleSlow;
        public float centerWindAngleFast;
        public float verticalCycleSlow;
        public float horizontalCycleSlow;
        public float verticalAngleWidthSlow;
        public float horizontalAngleWidthSlow;
        public float verticalCycleFast;
        public float horizontalCycleFast;
        public float verticalAngleWidthFast;
        public float horizontalAngleWidthFast;
        public bool IsEnableHipMoveParam;
        public float HipMoveInfluenceDistance;
        public float HipMoveInfluenceMaxDistance;
        public bool UseCorrectScaleCalc;
    }
}
