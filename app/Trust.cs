using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Arsenal
{
    // Authenticode check for third-party installers (Steam, Discord): a valid signature and the signer's name.
    static class Trust
    {
        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileData
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, IntPtr data);

        // Signer name of a file with a valid Authenticode signature, otherwise null.
        public static string Signer(string path)
        {
            var file = new FileData { cbStruct = (uint)Marshal.SizeOf(typeof(FileData)), pcwszFilePath = path };
            var pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileData)));
            var pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustData)));
            Marshal.StructureToPtr(file, pFile, false);
            try
            {
                var data = new TrustData
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(TrustData)),
                    dwUIChoice = 2,              // WTD_UI_NONE
                    fdwRevocationChecks = 0,     // WTD_REVOKE_NONE
                    dwUnionChoice = 1,           // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 1,           // WTD_STATEACTION_VERIFY
                    dwProvFlags = 0x10 | 0x1000  // no revocation lookups, cached URLs only: works before the network is set up
                };
                Marshal.StructureToPtr(data, pData, false);
                var result = WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, pData);
                data = (TrustData)Marshal.PtrToStructure(pData, typeof(TrustData));
                data.dwStateAction = 2;          // WTD_STATEACTION_CLOSE
                Marshal.StructureToPtr(data, pData, false);
                WinVerifyTrust(IntPtr.Zero, GenericVerifyV2, pData);
                if (result != 0) return null;
                using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                    return cert.GetNameInfo(X509NameType.SimpleName, false);
            }
            finally
            {
                Marshal.DestroyStructure(pFile, typeof(FileData));
                Marshal.FreeHGlobal(pFile);
                Marshal.FreeHGlobal(pData);
            }
        }
    }
}
