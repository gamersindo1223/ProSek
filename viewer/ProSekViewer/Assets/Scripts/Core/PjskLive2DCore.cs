using System;
using System.Runtime.InteropServices;
using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// The Cubism Core model API as exported by PurismCore.
    ///
    /// The game ships its own Live2D runtime, but the native core inside the APK is
    /// arm64-only and cannot be used on Windows or x86_64 Android. PurismCore is an
    /// MIT-licensed reimplementation of the same ABI (no Live2D code, no SDK
    /// licence needed), so the documented Cubism Core functions are called
    /// unchanged here. Only the model API is bound: rendering is done with Unity
    /// meshes in <see cref="ProSek.Viewer.Live2DViewer"/>.
    ///
    /// These bindings target the v6 ABI, which is what the shipped binaries were
    /// built with. v6 renames `csmGetDrawableRenderOrders` to `csmGetRenderOrders`
    /// and adds `csmGetDrawableBlendModes`; the v5 names do not exist in the
    /// library and would throw EntryPointNotFoundException.
    /// </summary>
    public static class PjskLive2DCore
    {
        /// <summary>Library name without extension; Unity resolves .dll / lib*.so.</summary>
        public const string Library = PjskGeneratedConfig.Live2DCoreLibrary;

        /// <summary>Drawable constant-flag bits, from the Cubism Core header.</summary>
        public const int BlendAdditive = 1 << 0;
        public const int BlendMultiplicative = 1 << 1;
        public const int IsDoubleSided = 1 << 2;
        public const int IsInvertedMask = 1 << 3;

        /// <summary>Drawable dynamic-flag bits, from the Cubism Core header.</summary>
        public const int IsVisible = 1 << 0;

        /// <summary>v6 color blend modes; Normal plus the additive/multiply variants.</summary>
        public const int ColorBlendNormal = 0;
        public const int ColorBlendAddCompatible = 1;
        public const int ColorBlendMultiplyCompatible = 2;
        public const int ColorBlendAdd = 3;
        public const int ColorBlendAddGlow = 4;
        public const int ColorBlendMultiply = 6;

        [StructLayout(LayoutKind.Sequential)]
        public struct Vector2
        {
            public float X;
            public float Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Vector4
        {
            public float X;
            public float Y;
            public float Z;
            public float W;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint csmGetVersion();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint csmGetLatestMocVersion();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint csmGetMocVersion(IntPtr mocBytes, uint size);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmHasMocConsistency(IntPtr mocBytes, uint size);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmReviveMocInPlace(IntPtr address, uint size);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint csmGetSizeofModel(IntPtr moc);

        [DllImport(Library, EntryPoint = "csmInitializeModelInPlace", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr InitializeModel(IntPtr moc, IntPtr address, uint size);

        // Live2DModel owns the allocation and doesn't expose its handle. Borrow the
        // result of this synchronous construction only; don't keep a global registry
        // of native pointers or depend on the model's private memory layout.
        [ThreadStatic] private static Action<IntPtr> _onInitialize;

        internal static T CreateWithHandle<T>(Func<T> create, out IntPtr handle)
        {
            IntPtr result = IntPtr.Zero;
            var previous = _onInitialize;
            _onInitialize = p => result = p;
            try { return create(); }
            finally
            {
                _onInitialize = previous;
                handle = result;
            }
        }

        public static IntPtr csmInitializeModelInPlace(IntPtr moc, IntPtr address, uint size)
        {
            IntPtr model = InitializeModel(moc, address, size);
            _onInitialize?.Invoke(model);
            return model;
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void csmUpdateModel(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void csmReadCanvasInfo(
            IntPtr model, out Vector2 sizeInPixels, out Vector2 originInPixels,
            out float pixelsPerUnit);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmGetParameterCount(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterIds(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterTypes(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterMinimumValues(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterMaximumValues(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterDefaultValues(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetParameterValues(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmGetPartCount(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetPartIds(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetPartOpacities(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetPartParentPartIndices(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmGetDrawableCount(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableIds(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableConstantFlags(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableDynamicFlags(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableTextureIndices(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableDrawOrders(IntPtr model);

        /// <summary>v6 replacement for csmGetDrawableRenderOrders.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetRenderOrders(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableBlendModes(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableOpacities(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableMaskCounts(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableMasks(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableVertexCounts(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableVertexPositions(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableVertexUvs(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableIndexCounts(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableIndices(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableMultiplyColors(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableScreenColors(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetDrawableParentPartIndices(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void csmResetDrawableDynamicFlags(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmGetMocError(IntPtr moc);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int csmGetLastError(IntPtr model);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr csmGetErrorString(int error);

        /// <summary>Text for a Core error code, for log lines.</summary>
        public static string ErrorString(int error)
        {
            IntPtr p = csmGetErrorString(error);
            return p == IntPtr.Zero ? $"error {error}" : Marshal.PtrToStringAnsi(p);
        }

        /// <summary>Read a <c>const char**</c> of <paramref name="count"/> entries.</summary>
        public static string[] ReadStrings(IntPtr array, int count)
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                result[i] = p == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(p);
            }
            return result;
        }

        /// <summary>Read a <c>const T*</c> array of floats.</summary>
        public static float[] ReadFloats(IntPtr array, int count)
        {
            var result = new float[count];
            if (count > 0)
            {
                Marshal.Copy(array, result, 0, count);
            }
            return result;
        }

        /// <summary>Read a <c>const T*</c> array of ints.</summary>
        public static int[] ReadInts(IntPtr array, int count)
        {
            var result = new int[count];
            if (count > 0)
            {
                Marshal.Copy(array, result, 0, count);
            }
            return result;
        }

        /// <summary>
        /// Read a <c>const csmFlags*</c> array. csmFlags is <c>unsigned char</c>,
        /// not int: reading it as int would pack four drawables' flags into one
        /// element and run off the end of the array.
        /// </summary>
        public static int[] ReadFlags(IntPtr array, int count)
        {
            var result = new int[count];
            if (count > 0)
            {
                var bytes = new byte[count];
                Marshal.Copy(array, bytes, 0, count);
                for (int i = 0; i < count; i++)
                {
                    result[i] = bytes[i];
                }
            }
            return result;
        }

        /// <summary>Read a <c>const unsigned short*</c> array.</summary>
        public static ushort[] ReadUShorts(IntPtr array, int count)
        {
            var result = new ushort[count];
            if (count > 0)
            {
                // Marshal has no ushort overload; short shares the layout, and the
                // cast restores values above 32767 bit for bit.
                var signed = new short[count];
                Marshal.Copy(array, signed, 0, count);
                for (int i = 0; i < count; i++)
                {
                    result[i] = (ushort)signed[i];
                }
            }
            return result;
        }

        /// <summary>Read a <c>const T**</c> array of pointers.</summary>
        public static IntPtr[] ReadPointers(IntPtr array, int count)
        {
            var result = new IntPtr[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Marshal.ReadIntPtr(array, i * IntPtr.Size);
            }
            return result;
        }

        /// <summary>Read a <c>const csmVector4*</c> array.</summary>
        public static Vector4[] ReadVector4s(IntPtr array, int count)
        {
            var result = new Vector4[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = Marshal.PtrToStructure<Vector4>(array + i * 16);
            }
            return result;
        }
    }
}
