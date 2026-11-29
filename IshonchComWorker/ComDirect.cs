using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using TYPEKIND = System.Runtime.InteropServices.ComTypes.TYPEKIND;
using TYPEATTR = System.Runtime.InteropServices.ComTypes.TYPEATTR;

namespace Ishonch.ComWorker
{
    /// <summary>
    /// comcntr.dll ni ro'yxatdan o'tkazmasdan (regsvr32 va administrator ruxsatisiz) ishlatish:
    /// DLL yuklanadi, uning tip kutubxonasidan «COMConnector» klassining CLSID i topiladi va obyekt
    /// to'g'ridan-to'g'ri DllGetClassObject → IClassFactory.CreateInstance orqali yaratiladi.
    /// Kech bog'lanish (IDispatch) tip kutubxonasini so'rashi mumkin — u faqat joriy foydalanuvchi uchun
    /// ro'yxatga yoziladi (RegisterTypeLibForUser, admin kerak emas).
    /// </summary>
    public static class ComDirect
    {
        const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;
        static readonly Guid IID_IClassFactory = new Guid("00000001-0000-0000-C000-000000000046");
        static readonly Guid IID_IDispatch = new Guid("00020400-0000-0000-C000-000000000046");

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void LoadTypeLibEx(string file, int regKind, out ITypeLib typeLib);

        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterTypeLibForUser(ITypeLib typeLib, string fullPath, string helpDir);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int DllGetClassObjectFn([MarshalAs(UnmanagedType.LPStruct)] Guid clsid, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr factory);

        [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IClassFactory
        {
            [PreserveSig] int CreateInstance(IntPtr outer, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr obj);
            [PreserveSig] int LockServer(bool lockServer);
        }

        /// <summary>comcntr.dll dan COMConnector obyektini yaratadi. Xato bo'lsa — tushunarli matn bilan istisno.</summary>
        public static object Create(string dll)
        {
            if (!File.Exists(dll)) throw new FileNotFoundException("comcntr.dll topilmadi: " + dll);
            var module = LoadLibraryEx(dll, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (module == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                // 193 = ERROR_BAD_EXE_FORMAT: DLL boshqa bitlikda (32/64)
                throw new COMException((err == 193 ? "WRONG_BITNESS: " : "") + "comcntr.dll yuklanmadi (Win32 xato " + err + "): " + dll, unchecked((int)0x80040154));
            }

            LoadTypeLibEx(dll, 0 /* REGKIND_NONE */, out var typeLib);
            var clsid = FindCoClass(typeLib, "COMConnector");
            // Ro'yxatga faqat joriy foydalanuvchi uchun (HKCU) — IDispatch nomlarni topa olishi uchun; xato bo'lsa ham davom etamiz
            try { RegisterTypeLibForUser(typeLib, dll, Path.GetDirectoryName(dll)); } catch { /* ixtiyoriy */ }

            var proc = GetProcAddress(module, "DllGetClassObject");
            if (proc == IntPtr.Zero) throw new COMException("comcntr.dll da DllGetClassObject yo'q: " + dll, unchecked((int)0x80040154));
            var getClassObject = (DllGetClassObjectFn)Marshal.GetDelegateForFunctionPointer(proc, typeof(DllGetClassObjectFn));
            var hr = getClassObject(clsid, IID_IClassFactory, out var factoryPtr);
            if (hr != 0) throw new COMException("comcntr.dll klass fabrikasini bermadi (0x" + hr.ToString("X8") + ")", hr);

            var factory = (IClassFactory)Marshal.GetObjectForIUnknown(factoryPtr);
            Marshal.Release(factoryPtr);
            hr = factory.CreateInstance(IntPtr.Zero, IID_IDispatch, out var objPtr);
            if (hr != 0) throw new COMException("COMConnector obyekti yaratilmadi (0x" + hr.ToString("X8") + ")", hr);
            var obj = Marshal.GetObjectForIUnknown(objPtr);
            Marshal.Release(objPtr);
            return obj;
        }

        /// <summary>Tip kutubxonasidan nomi berilgan (yoki «COMConnector» bilan tugaydigan) coclass CLSID i.</summary>
        static Guid FindCoClass(ITypeLib lib, string name)
        {
            var count = lib.GetTypeInfoCount();
            for (var i = 0; i < count; i++)
            {
                lib.GetTypeInfoType(i, out var kind);
                if (kind != TYPEKIND.TKIND_COCLASS) continue;
                lib.GetDocumentation(i, out var typeName, out _, out _, out _);
                if (typeName == null || !typeName.EndsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                lib.GetTypeInfo(i, out var info);
                info.GetTypeAttr(out var attrPtr);
                try
                {
                    var attr = (TYPEATTR)Marshal.PtrToStructure(attrPtr, typeof(TYPEATTR));
                    return attr.guid;
                }
                finally
                {
                    info.ReleaseTypeAttr(attrPtr);
                }
            }
            throw new COMException("comcntr.dll tip kutubxonasida COMConnector klassi topilmadi.", unchecked((int)0x80040154));
        }
    }
}
