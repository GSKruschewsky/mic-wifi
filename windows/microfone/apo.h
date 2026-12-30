// O pedaço da API de componentes de áudio do Windows (audioenginebaseapo.h) que o AloMic usa.
// O compilador livre não traz esse cabeçalho; os identificadores foram conferidos com os do audioeng.dll.
#pragma once
#include <windows.h>
#include <unknwn.h>
#include <audioapotypes.h>

#define APOERR_ALREADY_INITIALIZED       ((HRESULT)0x887D0001)
#define APOERR_NOT_INITIALIZED           ((HRESULT)0x887D0002)
#define APOERR_FORMAT_NOT_SUPPORTED      ((HRESULT)0x887D0003)
#define APOERR_ALREADY_UNLOCKED          ((HRESULT)0x887D0006)
#define APOERR_NUM_CONNECTIONS_INVALID   ((HRESULT)0x887D0007)
#define APOERR_INVALID_CONNECTION_FORMAT ((HRESULT)0x887D0009)
#define APOERR_APO_LOCKED                ((HRESULT)0x887D000A)

enum APO_FLAG { APO_FLAG_DEFAULT = 0x0000000E };       // mesma quantidade de amostras, taxa e bits na entrada e na saída

struct APO_REG_PROPERTIES {
    CLSID clsid;
    APO_FLAG Flags;
    WCHAR szFriendlyName[256], szCopyrightInfo[256];
    UINT32 u32MajorVersion, u32MinorVersion;
    UINT32 u32MinInputConnections, u32MaxInputConnections, u32MinOutputConnections, u32MaxOutputConnections;
    UINT32 u32MaxInstances, u32NumAPOInterfaces;
    IID iidAPOInterfaceList[1];
};

MIDL_INTERFACE("4E997F73-B71F-4798-873B-ED7DFCF15B4D") IAudioMediaType : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL *) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType *, DWORD *) = 0;
    virtual const WAVEFORMATEX *STDMETHODCALLTYPE GetAudioFormat() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(void *) = 0;
};

struct APO_CONNECTION_DESCRIPTOR {
    int Type;
    UINT_PTR pBuffer;
    UINT32 u32MaxFrameCount;
    IAudioMediaType *pFormat;
    UINT32 u32Signature;
};

MIDL_INTERFACE("FD7F2B29-24D0-4B5C-B177-592C39F9CA10") IAudioProcessingObject : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Reset() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME *) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES **) = 0;
    virtual HRESULT STDMETHODCALLTYPE Initialize(UINT32, BYTE *) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType *, IAudioMediaType *, IAudioMediaType **) = 0;
    virtual HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType *, IAudioMediaType *, IAudioMediaType **) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32 *) = 0;
};
MIDL_INTERFACE("9E1D6A6D-DDBC-4E95-A4C7-AD64BA37846C") IAudioProcessingObjectRT : public IUnknown {
    virtual void STDMETHODCALLTYPE APOProcess(UINT32, APO_CONNECTION_PROPERTY **, UINT32, APO_CONNECTION_PROPERTY **) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32) = 0;
    virtual UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32) = 0;
};
MIDL_INTERFACE("0E5ED805-ABA6-49C3-8F9A-2B8C889C4FA8") IAudioProcessingObjectConfiguration : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE LockForProcess(UINT32, APO_CONNECTION_DESCRIPTOR **, UINT32, APO_CONNECTION_DESCRIPTOR **) = 0;
    virtual HRESULT STDMETHODCALLTYPE UnlockForProcess() = 0;
};
MIDL_INTERFACE("5FA00F27-ADD6-499A-8A9D-6B98521FA75B") IAudioSystemEffects : public IUnknown {};
MIDL_INTERFACE("BAFE99D2-7436-44CE-9E0E-4D89AFBFFF56") IAudioSystemEffects2 : public IAudioSystemEffects {
    virtual HRESULT STDMETHODCALLTYPE GetEffectsList(LPGUID *, UINT *, HANDLE) = 0;
};

#ifdef __CRT_UUID_DECL
__CRT_UUID_DECL(IAudioMediaType, 0x4e997f73, 0xb71f, 0x4798, 0x87, 0x3b, 0xed, 0x7d, 0xfc, 0xf1, 0x5b, 0x4d)
__CRT_UUID_DECL(IAudioProcessingObject, 0xfd7f2b29, 0x24d0, 0x4b5c, 0xb1, 0x77, 0x59, 0x2c, 0x39, 0xf9, 0xca, 0x10)
__CRT_UUID_DECL(IAudioProcessingObjectRT, 0x9e1d6a6d, 0xddbc, 0x4e95, 0xa4, 0xc7, 0xad, 0x64, 0xba, 0x37, 0x84, 0x6c)
__CRT_UUID_DECL(IAudioProcessingObjectConfiguration, 0x0e5ed805, 0xaba6, 0x49c3, 0x8f, 0x9a, 0x2b, 0x8c, 0x88, 0x9c, 0x4f, 0xa8)
__CRT_UUID_DECL(IAudioSystemEffects, 0x5fa00f27, 0xadd6, 0x499a, 0x8a, 0x9d, 0x6b, 0x98, 0x52, 0x1f, 0xa7, 0x5b)
__CRT_UUID_DECL(IAudioSystemEffects2, 0xbafe99d2, 0x7436, 0x44ce, 0x9e, 0x0e, 0x4d, 0x89, 0xaf, 0xbf, 0xff, 0x56)
#endif
