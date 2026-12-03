using System.Runtime.InteropServices;

namespace SwapLR;

/// <summary>
/// Réglages audio de Windows sans interface publique : choisir la sortie par défaut et réactiver une sortie
/// désactivée. C'est l'interface qu'utilise le panneau Son lui-même (IPolicyConfig).
/// </summary>
static class Policy
{
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    class PolicyConfigClient { }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        // Les dix premières méthodes ne servent pas ici ; elles gardent seulement la place dans la table.
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

    /// <summary>Fait de cette sortie la sortie par défaut (sons du système et multimédia, pas les appels).</summary>
    public static void SetDefault(string id)
    {
        var config = (IPolicyConfig)new PolicyConfigClient();
        try
        {
            Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(id, 0));   // console
            Marshal.ThrowExceptionForHR(config.SetDefaultEndpoint(id, 1));   // multimédia
        }
        finally { Marshal.ReleaseComObject(config); }
    }

    /// <summary>Active (ou désactive) une sortie, comme la case du panneau Son.</summary>
    public static void SetEnabled(string id, bool enabled)
    {
        var config = (IPolicyConfig)new PolicyConfigClient();
        try { Marshal.ThrowExceptionForHR(config.SetEndpointVisibility(id, enabled)); }
        finally { Marshal.ReleaseComObject(config); }
    }
}
