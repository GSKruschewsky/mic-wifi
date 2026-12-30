// Microfone do Alô: componente de áudio (APO) que o próprio serviço de som do Windows carrega.
// Fica na entrada "Line In" da placa-mãe, que ninguém usa. O som do conector é ignorado: no lugar dele
// sai a voz que o Alo.exe deixa numa memória compartilhada. Para os outros programas é um microfone comum.
//
// A memória é um anel de amostras (48 kHz, mono, float). O Alo.exe só escreve "written"; daqui sai "clock",
// que anda no ritmo da placa de som, e um aviso (evento) a cada bloco lido. Espelhado em src/MicOut.cs.
#define INITGUID
#include <windows.h>
#include <mmreg.h>
#include <sddl.h>
#include <objbase.h>
#include <new>
#include "apo.h"

// {B4AFAD2A-6E3B-4225-9C1C-975A4AA91E62}
static const CLSID CLSID_AloMic = { 0xb4afad2a, 0x6e3b, 0x4225, { 0x9c, 0x1c, 0x97, 0x5a, 0x4a, 0xa9, 0x1e, 0x62 } };

static const UINT32 MAGIC = 0x4D4F4C41, VERSION = 1, CAPACITY = 16384;   // 341 ms
static const int RATE = 48000;

struct Shared {
    volatile UINT32 magic, version, capacity;
    volatile LONG master;           // leitor que marca o ritmo (pode haver mais de um programa ouvindo)
    volatile LONG64 written;        // total de amostras escritas pelo app
    volatile LONG64 clock;          // total de amostras consumidas
    volatile LONG64 appBeat;        // último sinal de vida do app (GetTickCount64)
    volatile LONG64 micBeat;        // última vez que alguém ouviu o microfone
    volatile LONG64 owner;          // qual Alo.exe está escrevendo (só um de cada vez)
    volatile LONG64 reserved;
    float ring[CAPACITY];
};
static_assert(__builtin_offsetof(Shared, written) == 16 && __builtin_offsetof(Shared, ring) == 64, "layout");

static volatile LONG objects, nextId;

static float sample(const Shared *m, LONG64 p) { return p < 0 ? 0 : m->ring[p & (CAPACITY - 1)]; }

static bool isFloat(const WAVEFORMATEX *w) {
    if (!w || w->wBitsPerSample != 32 || w->nChannels == 0 || w->nSamplesPerSec < 8000) return false;
    if (w->wFormatTag == WAVE_FORMAT_IEEE_FLOAT) return true;
    return w->wFormatTag == WAVE_FORMAT_EXTENSIBLE && w->cbSize >= 22 &&
           ((const WAVEFORMATEXTENSIBLE *)w)->SubFormat.Data1 == WAVE_FORMAT_IEEE_FLOAT;
}

static HANDLE securedSection(const wchar_t *sddl, bool event) {
    SECURITY_ATTRIBUTES sa = { sizeof sa, nullptr, FALSE };
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &sa.lpSecurityDescriptor, nullptr)) return nullptr;
    HANDLE h = event ? CreateEventW(&sa, FALSE, FALSE, L"Global\\AloMicrofoneRitmo")
                     : CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(Shared), L"Global\\AloMicrofone");
    LocalFree(sa.lpSecurityDescriptor);
    return h;
}

class AloMic final : public IAudioProcessingObject, public IAudioProcessingObjectRT,
                     public IAudioProcessingObjectConfiguration, public IAudioSystemEffects2 {
    // O Windows pode embutir este objeto em outro (agregação COM): o IUnknown "de dentro" fica separado.
    struct Inner final : IUnknown {
        AloMic *me;
        STDMETHODIMP QueryInterface(REFIID iid, void **out) override { return me->query(iid, out); }
        STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&me->refs); }
        STDMETHODIMP_(ULONG) Release() override {
            LONG n = InterlockedDecrement(&me->refs);
            if (n == 0) delete me;
            return n;
        }
    };

    Inner inner;
    IUnknown *outer;
    volatile LONG refs = 1;
    LONG id;
    bool initialized = false, locked = false;
    UINT32 channels = 2, maxFrames = 0;

    HANDLE section = nullptr, tick = nullptr;
    Shared *mem = nullptr;
    double step = 1, pos = 0;
    bool synced = false;
    float last = 0, gain = 0, gainStep = 1.0f / 240;

    HRESULT query(REFIID iid, void **out) {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown) *out = &inner;
        else if (iid == __uuidof(IAudioProcessingObject)) *out = static_cast<IAudioProcessingObject *>(this);
        else if (iid == __uuidof(IAudioProcessingObjectRT)) *out = static_cast<IAudioProcessingObjectRT *>(this);
        else if (iid == __uuidof(IAudioProcessingObjectConfiguration)) *out = static_cast<IAudioProcessingObjectConfiguration *>(this);
        else if (iid == __uuidof(IAudioSystemEffects)) *out = static_cast<IAudioSystemEffects *>(this);
        else if (iid == __uuidof(IAudioSystemEffects2)) *out = static_cast<IAudioSystemEffects2 *>(this);
        else { *out = nullptr; return E_NOINTERFACE; }
        static_cast<IUnknown *>(*out)->AddRef();
        return S_OK;
    }

    ~AloMic() {
        if (mem) UnmapViewOfFile(mem);
        if (section) CloseHandle(section);
        if (tick) CloseHandle(tick);
        InterlockedDecrement(&objects);
    }

public:
    explicit AloMic(IUnknown *aggregator) {
        InterlockedIncrement(&objects);
        id = (LONG)(GetCurrentProcessId() << 8) + InterlockedIncrement(&nextId);
        inner.me = this;
        outer = aggregator ? aggregator : &inner;
    }
    IUnknown *unknown() { return &inner; }

    STDMETHODIMP QueryInterface(REFIID iid, void **out) override { return outer->QueryInterface(iid, out); }
    STDMETHODIMP_(ULONG) AddRef() override { return outer->AddRef(); }
    STDMETHODIMP_(ULONG) Release() override { return outer->Release(); }

    // --- IAudioProcessingObject
    STDMETHODIMP Reset() override { return S_OK; }

    STDMETHODIMP GetLatency(HNSTIME *time) override {
        if (!time) return E_POINTER;
        *time = 0;
        return S_OK;
    }

    STDMETHODIMP GetRegistrationProperties(APO_REG_PROPERTIES **out) override {
        if (!out) return E_POINTER;
        auto p = (APO_REG_PROPERTIES *)CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES));
        if (!p) return E_OUTOFMEMORY;
        ZeroMemory(p, sizeof *p);
        p->clsid = CLSID_AloMic;
        p->Flags = APO_FLAG_DEFAULT;
        lstrcpynW(p->szFriendlyName, L"Al\u00f4 (microfone do celular)", 256);
        p->u32MajorVersion = 1;
        p->u32MinInputConnections = p->u32MaxInputConnections = 1;
        p->u32MinOutputConnections = p->u32MaxOutputConnections = 1;
        p->u32MaxInstances = 0xFFFFFFFF;
        p->u32NumAPOInterfaces = 1;
        p->iidAPOInterfaceList[0] = __uuidof(IAudioProcessingObject);
        *out = p;
        return S_OK;
    }

    STDMETHODIMP Initialize(UINT32, BYTE *) override {
        if (initialized) return APOERR_ALREADY_INITIALIZED;
        initialized = true;
        return S_OK;
    }

    // Entrada e saída no mesmo formato (o do Windows: float de 32 bits); a conta de taxa é feita na leitura.
    HRESULT negotiate(IAudioMediaType *opposite, IAudioMediaType *asked, IAudioMediaType **answer) {
        if (!asked || !answer) return E_POINTER;
        *answer = nullptr;
        const WAVEFORMATEX *a = asked->GetAudioFormat(), *o = opposite ? opposite->GetAudioFormat() : nullptr;
        bool good = isFloat(a), oppositeGood = isFloat(o);
        if (good && (!oppositeGood || (a->nChannels == o->nChannels && a->nSamplesPerSec == o->nSamplesPerSec))) {
            asked->AddRef();
            *answer = asked;
            return S_OK;
        }
        if (!oppositeGood) return APOERR_FORMAT_NOT_SUPPORTED;
        opposite->AddRef();
        *answer = opposite;
        return S_FALSE;
    }
    STDMETHODIMP IsInputFormatSupported(IAudioMediaType *o, IAudioMediaType *a, IAudioMediaType **r) override { return negotiate(o, a, r); }
    STDMETHODIMP IsOutputFormatSupported(IAudioMediaType *o, IAudioMediaType *a, IAudioMediaType **r) override { return negotiate(o, a, r); }

    STDMETHODIMP GetInputChannelCount(UINT32 *count) override {
        if (!count) return E_POINTER;
        *count = channels;
        return S_OK;
    }

    // --- IAudioProcessingObjectConfiguration
    STDMETHODIMP LockForProcess(UINT32 inputs, APO_CONNECTION_DESCRIPTOR **in, UINT32 outputs, APO_CONNECTION_DESCRIPTOR **out) override {
        if (!initialized) return APOERR_NOT_INITIALIZED;
        if (locked) return APOERR_APO_LOCKED;
        if (inputs != 1 || outputs != 1 || !in || !out || !in[0] || !out[0]) return APOERR_NUM_CONNECTIONS_INVALID;
        const WAVEFORMATEX *w = out[0]->pFormat ? out[0]->pFormat->GetAudioFormat() : nullptr;
        const WAVEFORMATEX *v = in[0]->pFormat ? in[0]->pFormat->GetAudioFormat() : nullptr;
        if (!isFloat(w) || !isFloat(v) || w->nChannels != v->nChannels || w->nSamplesPerSec != v->nSamplesPerSec)
            return APOERR_INVALID_CONNECTION_FORMAT;
        channels = w->nChannels;
        maxFrames = out[0]->u32MaxFrameCount;
        step = (double)RATE / w->nSamplesPerSec;
        gainStep = 200.0f / w->nSamplesPerSec;       // entra em 5 ms
        synced = false;
        pos = 0;
        last = 0;
        connect();
        locked = true;
        return S_OK;
    }

    STDMETHODIMP UnlockForProcess() override {
        if (!locked) return APOERR_ALREADY_UNLOCKED;
        locked = false;
        if (mem) InterlockedCompareExchange(&mem->master, 0, id);     // outro leitor assume já no próximo bloco
        return S_OK;
    }

    /// Sem a memória o microfone continua existindo, só que mudo: nunca atrapalha o som do Windows.
    void connect() {
        if (mem) return;
        // Serviços mandam; a pessoa que está usando o PC pode ler e escrever.
        if (!section) section = securedSection(L"D:(A;;GA;;;SY)(A;;GA;;;LS)(A;;GA;;;BA)(A;;0x7;;;IU)", false);
        if (!tick) tick = securedSection(L"D:(A;;GA;;;SY)(A;;GA;;;LS)(A;;GA;;;BA)(A;;0x100000;;;IU)", true);
        if (!section) return;
        mem = (Shared *)MapViewOfFile(section, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Shared));
        if (!mem) return;
        mem->capacity = CAPACITY;
        mem->version = VERSION;
        MemoryBarrier();
        mem->magic = MAGIC;
    }

    // --- IAudioProcessingObjectRT: roda a cada ~10 ms na linha de som do Windows. Nada aqui pode esperar.
    STDMETHODIMP_(void) APOProcess(UINT32, APO_CONNECTION_PROPERTY **in, UINT32, APO_CONNECTION_PROPERTY **out) override {
        UINT32 n = in[0]->u32ValidFrameCount;
        if (n > maxFrames) n = maxFrames;
        float *to = (float *)out[0]->pBuffer;
        bool sound = render(to, n);
        out[0]->u32ValidFrameCount = n;
        out[0]->u32BufferFlags = sound ? BUFFER_VALID : BUFFER_SILENT;
    }
    STDMETHODIMP_(UINT32) CalcInputFrames(UINT32 n) override { return n; }
    STDMETHODIMP_(UINT32) CalcOutputFrames(UINT32 n) override { return n; }

    // --- IAudioSystemEffects2: não é um efeito que a pessoa ligue e desligue.
    STDMETHODIMP GetEffectsList(LPGUID *list, UINT *count, HANDLE) override {
        if (!list || !count) return E_POINTER;
        *list = nullptr;
        *count = 0;
        return S_OK;
    }

private:
    bool render(float *to, UINT32 n) {
        Shared *m = mem;
        if (!m) { ZeroMemory(to, n * channels * sizeof(float)); return false; }

        LONG64 now = (LONG64)GetTickCount64();
        LONG chief = m->master;
        bool idle = now - m->micBeat > 100;         // fazia tempo que ninguém ouvia
        bool took = chief != id && (chief == 0 || idle) && InterlockedCompareExchange(&m->master, id, chief) == chief;
        bool lead = took || chief == id;
        LONG64 written = m->written;
        MemoryBarrier();

        // Começa sempre do presente. O segundo teste só acontece se algo estragar a memória.
        if (lead && (idle || (took && !synced) || m->clock > written || written - m->clock > CAPACITY)) { m->clock = written; synced = false; }
        bool alive = now - m->appBeat < 500;
        double need = n * step + 2;
        bool sound = false;

        if (synced && (pos > written + 1 || written - pos > CAPACITY - need - 960 || (!lead && pos + CAPACITY / 4 < m->clock))) synced = false;
        if (!synced && alive) {
            // Quem chega depois acompanha quem já estava ouvindo.
            if (m->clock > pos || pos > written + 1) pos = (double)m->clock;     // sem voltar para o que já tocou
            if (written - pos >= need) { synced = true; gain = 0; }
        }

        bool enough = synced && alive && written - pos >= need;
        if (!enough) synced = false;
        for (UINT32 i = 0; i < n; i++) {
            float s;
            if (enough) {
                LONG64 p = (LONG64)pos;
                float t = (float)(pos - p), b = sample(m, p);
                if (t == 0) s = b;
                else {
                    float a = sample(m, p - 1), c = sample(m, p + 1), d = sample(m, p + 2);
                    s = b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));
                }
                pos += step;
                if (!(s > -4 && s < 4)) s = 0;      // a memória é aberta a outros programas: nada de infinito ou NaN no som do Windows
                if (gain < 1) { gain += gainStep; if (gain > 1) gain = 1; s *= gain; }
                last = s;
            } else {
                last *= 0.985f;                     // faltou som: some sem estalo
                if (last < 1e-6f && last > -1e-6f) last = 0;
                s = last;
            }
            if (s != 0) sound = true;
            for (UINT32 c = 0; c < channels; c++) *to++ = s;
        }

        if (lead) {
            if (enough) m->clock = (LONG64)pos;
            m->micBeat = now;
            if (tick) SetEvent(tick);
        }
        return sound;
    }
};

class Factory final : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) { *out = static_cast<IClassFactory *>(this); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown *outer, REFIID iid, void **out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (outer && iid != IID_IUnknown) return E_NOINTERFACE;
        auto mic = new (std::nothrow) AloMic(outer);
        if (!mic) return E_OUTOFMEMORY;
        HRESULT hr = mic->unknown()->QueryInterface(iid, out);
        mic->unknown()->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override {
        if (lock) InterlockedIncrement(&objects); else InterlockedDecrement(&objects);
        return S_OK;
    }
};
static Factory factory;

extern "C" HRESULT WINAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void **out) {
    if (out) *out = nullptr;
    return clsid == CLSID_AloMic ? factory.QueryInterface(iid, out) : CLASS_E_CLASSNOTAVAILABLE;
}
extern "C" HRESULT WINAPI DllCanUnloadNow() { return objects == 0 ? S_OK : S_FALSE; }
BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, void *) {
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(h);
    return TRUE;
}
