using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using ProSek.Core;

// UnityEngine has its own Vector2/Vector4; the Core's structs are what the
// interop reads and writes, so they are aliased rather than shadowed.
using CoreVector2 = ProSek.Core.PjskLive2DCore.Vector2;
using CoreVector4 = ProSek.Core.PjskLive2DCore.Vector4;

namespace ProSek.Viewer
{
    /// <summary>
    /// One Live2D model living in unmanaged Cubism Core memory.
    ///
    /// The Core mutates two caller-owned buffers: the moc3 image (revived in place,
    /// 64-byte aligned) and a model work area (16-byte aligned). Both are allocated
    /// once here and freed in <see cref="Dispose"/>; the Core keeps pointers into
    /// them for the model's whole life, so the byte[] from the bundle cannot be
    /// handed over directly — a pinned managed array would move.
    ///
    /// Parameter values are mirrored in a managed float[] and flushed on
    /// <see cref="Refresh"/>. Reading them back after the update keeps the mirror
    /// equal to the Core's clamped values, which matters for parameters the Core
    /// itself drives (blend shapes).
    /// </summary>
    public sealed class Live2DModel : IDisposable
    {
        private const int MocAlignment = 64;
        private const int ModelAlignment = 16;

        private IntPtr _mocAllocation;
        private IntPtr _mocAddress;
        private IntPtr _moc;
        private IntPtr _modelAllocation;
        private IntPtr _model;
        private bool _disposed;

        private readonly int _drawableCount;
        private readonly int _partCount;

        private readonly string[] _drawableIds;
        private readonly int[] _textureIndices;
        private readonly int[] _renderOrders;
        private readonly int[] _drawOrders;
        private readonly int[] _constantFlags;
        private readonly int[] _blendModes;
        private readonly int[] _vertexCounts;
        private readonly int[] _indexCounts;
        private readonly int[] _maskCounts;
        private readonly int[] _parentPartIndices;
        private readonly int[][] _indices;
        private readonly CoreVector2[][] _uvs;
        private readonly IntPtr[] _vertexPositions;

        private readonly string[] _partIds;
        private readonly float[] _partOpacities;

        private readonly string[] _parameterIds;
        private readonly float[] _parameterValues;
        private readonly float[] _parameterMinimum;
        private readonly float[] _parameterMaximum;
        private readonly float[] _parameterDefault;
        private readonly Dictionary<string, int> _parameterLookup;
        private readonly IntPtr _parameterValuesPtr;

        private readonly float[] _opacities;
        private readonly int[] _dynamicFlags;
        private readonly byte[] _dynamicFlagBytes;
        private readonly CoreVector4[] _multiplyColors;
        private readonly CoreVector4[] _screenColors;

        private readonly CoreVector2 _canvasSize;
        private readonly CoreVector2 _canvasOrigin;
        private readonly float _pixelsPerUnit;
        private readonly uint _mocVersion;

        public Live2DModel(byte[] mocBytes)
        {
            if (mocBytes == null || mocBytes.Length < 64)
            {
                throw new ArgumentException("moc3 data is missing or truncated", nameof(mocBytes));
            }

            _mocAllocation = Marshal.AllocHGlobal(mocBytes.Length + MocAlignment);
            _mocAddress = Align(_mocAllocation, MocAlignment);
            Marshal.Copy(mocBytes, 0, _mocAddress, mocBytes.Length);

            _mocVersion = PjskLive2DCore.csmGetMocVersion(_mocAddress, (uint)mocBytes.Length);
            _moc = PjskLive2DCore.csmReviveMocInPlace(_mocAddress, (uint)mocBytes.Length);
            if (_moc == IntPtr.Zero)
            {
                Dispose();
                throw new InvalidOperationException(
                    $"csmReviveMocInPlace failed (moc version {_mocVersion}, {mocBytes.Length} bytes)");
            }

            uint modelSize = PjskLive2DCore.csmGetSizeofModel(_moc);
            if (modelSize == 0)
            {
                Dispose();
                throw new InvalidOperationException("csmGetSizeofModel returned 0");
            }
            _modelAllocation = Marshal.AllocHGlobal((int)modelSize + ModelAlignment);
            IntPtr modelAddress = Align(_modelAllocation, ModelAlignment);
            _model = PjskLive2DCore.csmInitializeModelInPlace(_moc, modelAddress, modelSize);
            if (_model == IntPtr.Zero)
            {
                int error = PjskLive2DCore.csmGetMocError(_moc);
                Dispose();
                throw new InvalidOperationException(
                    $"csmInitializeModelInPlace failed: {PjskLive2DCore.ErrorString(error)}");
            }

            PjskLive2DCore.csmReadCanvasInfo(_model, out _canvasSize, out _canvasOrigin, out _pixelsPerUnit);

            int parameterCount = PjskLive2DCore.csmGetParameterCount(_model);
            _parameterIds = PjskLive2DCore.ReadStrings(
                PjskLive2DCore.csmGetParameterIds(_model), parameterCount);
            _parameterMinimum = PjskLive2DCore.ReadFloats(
                PjskLive2DCore.csmGetParameterMinimumValues(_model), parameterCount);
            _parameterMaximum = PjskLive2DCore.ReadFloats(
                PjskLive2DCore.csmGetParameterMaximumValues(_model), parameterCount);
            _parameterDefault = PjskLive2DCore.ReadFloats(
                PjskLive2DCore.csmGetParameterDefaultValues(_model), parameterCount);
            // The Core starts at the defaults; the mirror must too, or the first
            // flush would snap every parameter to 0.
            _parameterValues = _parameterDefault.Length > 0
                ? (float[])_parameterDefault.Clone()
                : new float[parameterCount];
            _parameterValuesPtr = PjskLive2DCore.csmGetParameterValues(_model);
            _parameterLookup = new Dictionary<string, int>(parameterCount, StringComparer.Ordinal);
            for (int i = 0; i < parameterCount; i++)
            {
                // Duplicate ids are not legal in moc3, but a corrupt file should
                // not throw out of the constructor.
                if (!_parameterLookup.ContainsKey(_parameterIds[i]))
                {
                    _parameterLookup.Add(_parameterIds[i], i);
                }
            }

            _partCount = PjskLive2DCore.csmGetPartCount(_model);
            _partIds = PjskLive2DCore.ReadStrings(PjskLive2DCore.csmGetPartIds(_model), _partCount);
            _partOpacities = new float[_partCount];
            if (_partCount > 0)
            {
                Marshal.Copy(PjskLive2DCore.csmGetPartOpacities(_model), _partOpacities, 0, _partCount);
            }

            _drawableCount = PjskLive2DCore.csmGetDrawableCount(_model);
            _drawableIds = PjskLive2DCore.ReadStrings(
                PjskLive2DCore.csmGetDrawableIds(_model), _drawableCount);
            _textureIndices = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableTextureIndices(_model), _drawableCount);
            _drawOrders = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableDrawOrders(_model), _drawableCount);
            _renderOrders = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetRenderOrders(_model), _drawableCount);
            _constantFlags = PjskLive2DCore.ReadFlags(
                PjskLive2DCore.csmGetDrawableConstantFlags(_model), _drawableCount);
            _blendModes = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableBlendModes(_model), _drawableCount);
            _vertexCounts = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableVertexCounts(_model), _drawableCount);
            _indexCounts = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableIndexCounts(_model), _drawableCount);
            _maskCounts = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableMaskCounts(_model), _drawableCount);
            _parentPartIndices = PjskLive2DCore.ReadInts(
                PjskLive2DCore.csmGetDrawableParentPartIndices(_model), _drawableCount);

            IntPtr[] indexPointers = PjskLive2DCore.ReadPointers(
                PjskLive2DCore.csmGetDrawableIndices(_model), _drawableCount);
            IntPtr[] uvPointers = PjskLive2DCore.ReadPointers(
                PjskLive2DCore.csmGetDrawableVertexUvs(_model), _drawableCount);
            _indices = new int[_drawableCount][];
            _uvs = new CoreVector2[_drawableCount][];
            _vertexPositions = new IntPtr[_drawableCount];
            for (int i = 0; i < _drawableCount; i++)
            {
                ushort[] raw = PjskLive2DCore.ReadUShorts(indexPointers[i], _indexCounts[i]);
                var indices = new int[raw.Length];
                for (int k = 0; k < raw.Length; k++)
                {
                    indices[k] = raw[k];
                }
                _indices[i] = indices;
                _uvs[i] = ReadVector2s(uvPointers[i], _vertexCounts[i]);
            }

            _opacities = new float[_drawableCount];
            _dynamicFlags = new int[_drawableCount];
            _dynamicFlagBytes = new byte[_drawableCount];
            _multiplyColors = new CoreVector4[_drawableCount];
            _screenColors = new CoreVector4[_drawableCount];

            // First update populates vertex positions from the default parameters;
            // before it they are zeroed, and the bind-pose bounds would be empty.
            Refresh();
        }

        public int DrawableCount => _drawableCount;
        public string[] DrawableIds => _drawableIds;
        public int[] TextureIndices => _textureIndices;
        public int[] RenderOrders => _renderOrders;
        public int[] DrawOrders => _drawOrders;
        public int[] ConstantFlags => _constantFlags;
        public int[] BlendModes => _blendModes;
        public int[] VertexCounts => _vertexCounts;
        public int[] IndexCounts => _indexCounts;
        public int[] MaskCounts => _maskCounts;

        public int PartCount => _partCount;
        public string[] PartIds => _partIds;
        public float[] PartOpacities => _partOpacities;

        public int ParameterCount => _parameterIds.Length;
        public string[] ParameterIds => _parameterIds;
        public float[] Opacities => _opacities;
        public int[] DynamicFlags => _dynamicFlags;
        public CoreVector4[] MultiplyColors => _multiplyColors;
        public CoreVector4[] ScreenColors => _screenColors;

        public CoreVector2 CanvasSize => _canvasSize;
        public CoreVector2 CanvasOrigin => _canvasOrigin;
        public float PixelsPerUnit => _pixelsPerUnit;
        public uint MocVersion => _mocVersion;

        public int[] IndicesOf(int drawable) => _indices[drawable];
        public CoreVector2[] UvsOf(int drawable) => _uvs[drawable];

        /// <summary>Copy a drawable's current vertex positions (xy pairs) into <paramref name="destination"/>.</summary>
        public void CopyVertices(int drawable, float[] destination)
        {
            ThrowIfDisposed();
            int count = _vertexCounts[drawable] * 2;
            if (destination == null || destination.Length < count)
            {
                throw new ArgumentException(
                    $"buffer too small for drawable {drawable} ({count} floats)", nameof(destination));
            }
            Marshal.Copy(_vertexPositions[drawable], destination, 0, count);
        }

        /// <summary>A copy of one drawable's vertex positions, for building the mesh.</summary>
        public float[] GetVertices(int drawable)
        {
            var result = new float[_vertexCounts[drawable] * 2];
            CopyVertices(drawable, result);
            return result;
        }

        /// <summary>Model-space bounds of every drawable, as of the last refresh.</summary>
        public bool TryGetBounds(out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            var scratch = new float[0];
            for (int i = 0; i < _drawableCount; i++)
            {
                int count = _vertexCounts[i];
                if (count == 0)
                {
                    continue;
                }
                if (scratch.Length < count * 2)
                {
                    scratch = new float[count * 2];
                }
                CopyVertices(i, scratch);
                for (int v = 0; v < count; v++)
                {
                    float x = scratch[v * 2];
                    float y = scratch[v * 2 + 1];
                    if (x < min.x) min.x = x;
                    if (y < min.y) min.y = y;
                    if (x > max.x) max.x = x;
                    if (y > max.y) max.y = y;
                }
            }
            return max.x > min.x && max.y > min.y;
        }

        public bool HasParameter(string id) =>
            id != null && _parameterLookup.ContainsKey(id);

        public bool SetParameter(string id, float value)
        {
            if (id == null || !_parameterLookup.TryGetValue(id, out int index))
            {
                return false;
            }
            SetParameter(index, value);
            return true;
        }

        public void SetParameter(int index, float value)
        {
            if (index < 0 || index >= _parameterValues.Length)
            {
                return;
            }
            _parameterValues[index] = Mathf.Clamp(
                value, _parameterMinimum[index], _parameterMaximum[index]);
        }

        public float GetParameter(int index) =>
            index >= 0 && index < _parameterValues.Length ? _parameterValues[index] : 0f;

        public float GetParameterDefault(int index) =>
            index >= 0 && index < _parameterDefault.Length ? _parameterDefault[index] : 0f;

        public void ResetParameters()
        {
            Array.Copy(_parameterDefault, _parameterValues, _parameterValues.Length);
        }

        /// <summary>Flush parameters, let the Core deform the mesh, and read the result back.</summary>
        public void Refresh()
        {
            ThrowIfDisposed();
            if (_parameterValues.Length > 0)
            {
                Marshal.Copy(_parameterValues, 0, _parameterValuesPtr, _parameterValues.Length);
            }

            PjskLive2DCore.csmResetDrawableDynamicFlags(_model);
            PjskLive2DCore.csmUpdateModel(_model);

            // The Core clamps and may drive blend-shape parameters; the mirror must
            // follow, or the next flush would overwrite the Core's own values.
            if (_parameterValues.Length > 0)
            {
                Marshal.Copy(_parameterValuesPtr, _parameterValues, 0, _parameterValues.Length);
            }

            if (_partCount > 0)
            {
                Marshal.Copy(PjskLive2DCore.csmGetPartOpacities(_model), _partOpacities, 0, _partCount);
            }

            Marshal.Copy(PjskLive2DCore.csmGetDrawableDynamicFlags(_model), _dynamicFlagBytes, 0, _drawableCount);
            Marshal.Copy(PjskLive2DCore.csmGetDrawableOpacities(_model), _opacities, 0, _drawableCount);
            for (int i = 0; i < _drawableCount; i++)
            {
                _dynamicFlags[i] = _dynamicFlagBytes[i];
                // The Core does not fold part opacity into drawable opacity; the
                // official renderer multiplies it in, so a part faded out (a whole
                // arm, an accessory group) would otherwise keep drawing.
                int part = _parentPartIndices[i];
                if (part >= 0 && part < _partCount)
                {
                    _opacities[i] *= _partOpacities[part];
                }
            }

            ReadVector4sInto(PjskLive2DCore.csmGetDrawableMultiplyColors(_model), _multiplyColors);
            ReadVector4sInto(PjskLive2DCore.csmGetDrawableScreenColors(_model), _screenColors);

            // The vertex buffers live inside the model allocation and stay put, but
            // re-reading the pointer table costs one IntPtr per drawable and makes
            // the viewer immune to a Core that ever decides to move them.
            IntPtr positions = PjskLive2DCore.csmGetDrawableVertexPositions(_model);
            for (int i = 0; i < _drawableCount; i++)
            {
                _vertexPositions[i] = Marshal.ReadIntPtr(positions, i * IntPtr.Size);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _model = IntPtr.Zero;
            if (_modelAllocation != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_modelAllocation);
                _modelAllocation = IntPtr.Zero;
            }
            _moc = IntPtr.Zero;
            _mocAddress = IntPtr.Zero;
            if (_mocAllocation != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_mocAllocation);
                _mocAllocation = IntPtr.Zero;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(Live2DModel));
            }
        }

        private static IntPtr Align(IntPtr raw, int alignment)
        {
            long mask = alignment - 1;
            return new IntPtr((raw.ToInt64() + mask) & ~mask);
        }

        private static CoreVector2[] ReadVector2s(IntPtr pointer, int count)
        {
            var result = new CoreVector2[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Marshal.PtrToStructure<CoreVector2>(pointer + i * 8);
            }
            return result;
        }

        private static void ReadVector4sInto(IntPtr pointer, CoreVector4[] destination)
        {
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] = Marshal.PtrToStructure<CoreVector4>(pointer + i * 16);
            }
        }
    }
}
