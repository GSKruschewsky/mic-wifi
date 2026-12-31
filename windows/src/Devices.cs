using System;
using System.Runtime.InteropServices;

namespace Alo
{
    /// <summary>O pouco da API de som do Windows que o Alô usa.</summary>
    static class Devices
    {
        const int AllContexts = 23;

        /// <summary>Sempre COMException, para quem chama tratar um tipo só (ThrowExceptionForHR varia).</summary>
        public static void Check(int hr) { if (hr < 0) throw new COMException("Erro de áudio 0x" + hr.ToString("X8"), hr); }

        public static IMMDevice Open(string id)
        {
            IMMDevice device;
            Check(((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDevice(id, out device));
            return device;
        }

        public static object Activate(string id, Guid iid)
        {
            IMMDevice device = Open(id);
            try
            {
                object result;
                Check(device.Activate(ref iid, AllContexts, IntPtr.Zero, out result));
                return result;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        /// <summary>A saída (flow 0) ou entrada (flow 1) que o Windows usa por padrão em cada papel, ou nulo se não há nenhuma.</summary>
        public static string Default(int flow, int role)
        {
            IMMDevice device;
            if (((IMMDeviceEnumerator)new MMDeviceEnumerator()).GetDefaultAudioEndpoint(flow, role, out device) < 0 || device == null) return null;
            try
            {
                string id;
                return device.GetId(out id) < 0 ? null : id;
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        /// <summary>O formato em que o Alô fala e escuta: 48 kHz, estéreo, float. Quem pede libera com FreeHGlobal.</summary>
        public static IntPtr Format()
        {
            const int rate = 48000, channels = 2, bits = 32;
            int frame = channels * bits / 8;
            IntPtr p = Marshal.AllocHGlobal(40);
            Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));         // WAVEFORMATEXTENSIBLE
            Marshal.WriteInt16(p, 2, channels);
            Marshal.WriteInt32(p, 4, rate);
            Marshal.WriteInt32(p, 8, rate * frame);
            Marshal.WriteInt16(p, 12, (short)frame);
            Marshal.WriteInt16(p, 14, bits);
            Marshal.WriteInt16(p, 16, 22);
            Marshal.WriteInt16(p, 18, bits);
            Marshal.WriteInt32(p, 20, 3);                               // esquerda e direita
            Marshal.Copy(new Guid(3, 0, 0x10, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71).ToByteArray(), 0, p + 24, 16);
            return p;
        }
    }

    /// <summary>Escreve uma propriedade de uma entrada ou saída de som: texto, lista de textos, número, ou nulo para apagar.</summary>
    static class Property
    {
        /// <summary>Pelo caminho documentado do Windows. Só funciona como administrador.</summary>
        public static int Store(string id, PropertyKey key, object value)
        {
            IMMDevice device = Devices.Open(id);
            try
            {
                IPropertyStore store;
                int hr = device.OpenPropertyStore(2, out store);        // 2 = ler e escrever
                if (hr < 0) return hr;
                try
                {
                    hr = With(value, v => store.SetValue(ref key, v));
                    return hr < 0 ? hr : store.Commit();
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }

        /// <summary>Pelo caminho que o painel de Som do Windows usa. Não precisa de administrador.</summary>
        public static int Set(string id, bool effects, PropertyKey key, object value)
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            return With(value, v => policy.SetPropertyValue(id, effects ? 1 : 0, ref key, v));
        }

        /// <summary>Monta o valor do jeito que o Windows espera (PROPVARIANT) e desmonta depois.</summary>
        static int With(object value, Func<IntPtr, int> use)
        {
            IntPtr v = Marshal.AllocHGlobal(24), text = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(v, i, 0);
                var many = value as string[];
                var one = many != null ? many[0] : value as string;
                if (one != null) text = Marshal.StringToHGlobalUni(one);
                if (many != null)
                {
                    list = Marshal.AllocHGlobal(IntPtr.Size);
                    Marshal.WriteIntPtr(list, text);
                    Marshal.WriteInt16(v, 0, 0x1000 | 31);
                    Marshal.WriteInt32(v, 8, 1);
                    Marshal.WriteIntPtr(v, 16, list);
                }
                else if (one != null) { Marshal.WriteInt16(v, 0, 31); Marshal.WriteIntPtr(v, 8, text); }
                else if (value is int) { Marshal.WriteInt16(v, 0, 19); Marshal.WriteInt32(v, 8, (int)value); }
                return use(v);
            }
            finally
            {
                Marshal.FreeHGlobal(v);
                if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
            }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetValue(ref PropertyKey key, IntPtr value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint flags, long buffer, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, IntPtr position, IntPtr time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, IntPtr context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, IntPtr context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, IntPtr context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    /// <summary>Quem está com uma entrada ou saída aberta. Só o começo da interface: é o que o Alô usa.</summary>
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint process);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid Set;
        public int Id;
        public PropertyKey(string set, int id) { Set = new Guid(set); Id = id; }
        public string Name { get { return Set.ToString("B") + "," + Id; } }
    }

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    class PolicyConfig { }

    /// <summary>A interface que o próprio painel de Som do Windows usa para mudar as propriedades de uma entrada ou saída.</summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int original, out IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr device, IntPtr mix);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int original, IntPtr normal, IntPtr minimum);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int effects, ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int effects, ref PropertyKey key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }
}
