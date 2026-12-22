// The virtual camera of the go-live trial (.github/workflows/try-go-live.yml): never shipped, never part of Studio.
// Built twice: as a DLL (TRIAL_CAMERA_DLL), the media source Windows' camera service loads, and as the program
// that registers it with MFCreateVirtualCamera and keeps it there until its input closes.
#include <windows.h>
#include <initguid.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mfvirtualcamera.h>
#include <ks.h>
#include <ksproxy.h>
#include <ksmedia.h>
#include <wrl.h>
#include <atomic>
#include <cstdio>
#include <deque>
#include <iterator>
#include <mutex>
#include <thread>
#include "picture.h"

using Microsoft::WRL::ComPtr;
using namespace Microsoft::WRL;

// One class for each camera
DEFINE_GUID(CLSID_Camera1, 0x5b1d2f0a, 0x3c77, 0x4d5e, 0x9a, 0x61, 0x7e, 0x20, 0x4b, 0x8c, 0x11, 0x01);
DEFINE_GUID(CLSID_Camera2, 0x5b1d2f0a, 0x3c77, 0x4d5e, 0x9a, 0x61, 0x7e, 0x20, 0x4b, 0x8c, 0x11, 0x02);

#define TRY(call) do { HRESULT result_ = (call); if (FAILED(result_)) return result_; } while (0)

#ifdef TRIAL_CAMERA_DLL

// Every IMFMediaEventGenerator call goes to the queue
#define EVENTS(queue) \
    STDMETHODIMP GetEvent(DWORD flags, IMFMediaEvent** event) override { ComPtr<IMFMediaEventQueue> q = queue; return q ? q->GetEvent(flags, event) : MF_E_SHUTDOWN; } \
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback* callback, IUnknown* state) override { return queue ? queue->BeginGetEvent(callback, state) : MF_E_SHUTDOWN; } \
    STDMETHODIMP EndGetEvent(IMFAsyncResult* result, IMFMediaEvent** event) override { return queue ? queue->EndGetEvent(result, event) : MF_E_SHUTDOWN; } \
    STDMETHODIMP QueueEvent(MediaEventType type, REFGUID extended, HRESULT status, const PROPVARIANT* value) override { return queue ? queue->QueueEventParamVar(type, extended, status, value) : MF_E_SHUTDOWN; }

// No camera controls (zoom, exposure, ...)
#define NO_CONTROLS \
    STDMETHODIMP KsProperty(PKSPROPERTY, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); } \
    STDMETHODIMP KsMethod(PKSMETHOD, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); } \
    STDMETHODIMP KsEvent(PKSEVENT, ULONG, LPVOID, ULONG, ULONG*) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }

class CameraStream : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    ChainInterfaces<IMFMediaStream2, IMFMediaStream, IMFMediaEventGenerator>, IKsControl>
{
    IMFMediaSource* source = nullptr; // The source owns this stream
    int camera = 1;
    ComPtr<IMFMediaEventQueue> queue;
    ComPtr<IMFStreamDescriptor> descriptor;
    ComPtr<IMFAttributes> attributes;
    std::mutex gate;
    std::deque<ComPtr<IUnknown>> requests;
    std::thread worker;
    std::atomic<bool> running{ false };
    MF_STREAM_STATE state = MF_STREAM_STATE_STOPPED;

    HRESULT Send(IUnknown* token)
    {
        ComPtr<IMFMediaBuffer> buffer;
        ComPtr<IMF2DBuffer2> picture;
        TRY(MFCreate2DMediaBuffer(TRIAL_WIDTH, TRIAL_HEIGHT, MFVideoFormat_NV12.Data1, FALSE, &buffer));
        TRY(buffer.As(&picture));
        BYTE *line, *start; LONG stride; DWORD length;
        TRY(picture->Lock2DSize(MF2DBuffer_LockFlags_Write, &line, &stride, &start, &length));
        FILETIME now;
        GetSystemTimePreciseAsFileTime(&now);
        long long ticks = (long long)now.dwHighDateTime << 32 | now.dwLowDateTime;
        trial_picture(line, stride, (ticks - 116444736000000000) / 10000, camera);
        picture->Unlock2D();
        TRY(picture->GetContiguousLength(&length));
        TRY(buffer->SetCurrentLength(length));
        ComPtr<IMFSample> sample;
        TRY(MFCreateSample(&sample));
        TRY(sample->AddBuffer(buffer.Get()));
        TRY(sample->SetSampleTime(MFGetSystemTime()));
        TRY(sample->SetSampleDuration(333333));
        if (token) TRY(sample->SetUnknown(MFSampleExtension_Token, token));
        return queue->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample.Get());
    }

    void Run()
    {
        auto next = std::chrono::steady_clock::now();
        while (running)
        {
            next += std::chrono::microseconds(33333);
            std::this_thread::sleep_until(next);
            ComPtr<IUnknown> token;
            {
                std::lock_guard<std::mutex> lock(gate);
                if (requests.empty()) continue;
                token = requests.front();
                requests.pop_front();
            }
            Send(token.Get());
        }
    }

public:
    ~CameraStream() { Stop(); }

    HRESULT RuntimeClassInitialize(IMFMediaSource* owner, int number)
    {
        source = owner;
        camera = number;
        TRY(MFCreateEventQueue(&queue));
        TRY(MFCreateAttributes(&attributes, 4));
        ComPtr<IMFMediaType> type;
        TRY(MFCreateMediaType(&type));
        TRY(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        TRY(type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12));
        TRY(type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
        TRY(type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE));
        TRY(MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, TRIAL_WIDTH, TRIAL_HEIGHT));
        TRY(MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, 30, 1));
        TRY(MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1));
        TRY(type->SetUINT32(MF_MT_DEFAULT_STRIDE, TRIAL_WIDTH));
        TRY(MFCreateStreamDescriptor(0, 1, type.GetAddressOf(), &descriptor));
        ComPtr<IMFMediaTypeHandler> handler;
        TRY(descriptor->GetMediaTypeHandler(&handler));
        TRY(handler->SetCurrentMediaType(type.Get()));
        for (IMFAttributes* store : { attributes.Get(), static_cast<IMFAttributes*>(descriptor.Get()) })
        {
            TRY(store->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE));
            TRY(store->SetUINT32(MF_DEVICESTREAM_STREAM_ID, 0));
            TRY(store->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, 1));
            TRY(store->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color));
        }
        return S_OK;
    }

    IMFStreamDescriptor* Descriptor() { return descriptor.Get(); }
    IMFAttributes* Attributes() { return attributes.Get(); }

    HRESULT Start()
    {
        TRY(queue->QueueEventParamVar(MEStreamStarted, GUID_NULL, S_OK, nullptr));
        state = MF_STREAM_STATE_RUNNING;
        if (!running.exchange(true)) worker = std::thread([this] { Run(); });
        return S_OK;
    }

    void Stop()
    {
        running = false;
        if (worker.joinable()) worker.join();
        std::lock_guard<std::mutex> lock(gate);
        requests.clear();
        state = MF_STREAM_STATE_STOPPED;
    }

    void Shutdown()
    {
        Stop();
        if (queue) queue->Shutdown();
    }

    HRESULT Stopped() { return queue->QueueEventParamVar(MEStreamStopped, GUID_NULL, S_OK, nullptr); }

    EVENTS(queue)
    NO_CONTROLS

    STDMETHODIMP GetMediaSource(IMFMediaSource** value) override { *value = source; source->AddRef(); return S_OK; }
    STDMETHODIMP GetStreamDescriptor(IMFStreamDescriptor** value) override { return descriptor.CopyTo(value); }
    STDMETHODIMP RequestSample(IUnknown* token) override
    {
        if (!running) return MF_E_INVALIDREQUEST;
        std::lock_guard<std::mutex> lock(gate);
        requests.emplace_back(token);
        return S_OK;
    }
    STDMETHODIMP SetStreamState(MF_STREAM_STATE value) override
    {
        if (value == state) return S_OK;
        if (value == MF_STREAM_STATE_RUNNING) return Start();
        if (value == MF_STREAM_STATE_STOPPED) { Stop(); return Stopped(); }
        return MF_E_INVALID_STATE_TRANSITION;
    }
    STDMETHODIMP GetStreamState(MF_STREAM_STATE* value) override { *value = state; return S_OK; }
};

class CameraSource : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    ChainInterfaces<IMFMediaSource2, IMFMediaSourceEx, IMFMediaSource, IMFMediaEventGenerator>, IMFGetService, IKsControl>
{
    ComPtr<IMFMediaEventQueue> queue;
    ComPtr<IMFAttributes> attributes;
    ComPtr<IMFPresentationDescriptor> presentation;
    ComPtr<CameraStream> stream;
    std::mutex gate;
    bool seen = false;

public:
    HRESULT RuntimeClassInitialize(IMFAttributes* activation, int number)
    {
        TRY(MFCreateEventQueue(&queue));
        TRY(MFCreateAttributes(&attributes, 4));
        TRY(activation->CopyAllItems(attributes.Get()));
        ComPtr<IMFSensorProfileCollection> profiles;
        ComPtr<IMFSensorProfile> profile;
        TRY(MFCreateSensorProfileCollection(&profiles));
        TRY(MFCreateSensorProfile(KSCAMERAPROFILE_Legacy, 0, nullptr, &profile));
        TRY(profile->AddProfileFilter(0, L"((RES==;FRT<=30,1;SUT==))"));
        TRY(profiles->AddProfile(profile.Get()));
        TRY(attributes->SetUnknown(MF_DEVICEMFT_SENSORPROFILE_COLLECTION, profiles.Get()));
        TRY(MakeAndInitialize<CameraStream>(&stream, this, number));
        IMFStreamDescriptor* descriptor = stream->Descriptor();
        TRY(MFCreatePresentationDescriptor(1, &descriptor, &presentation));
        return presentation->SelectStream(0);
    }

    EVENTS(queue)
    NO_CONTROLS

    STDMETHODIMP GetCharacteristics(DWORD* value) override { *value = MFMEDIASOURCE_IS_LIVE; return queue ? S_OK : MF_E_SHUTDOWN; }
    STDMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor** value) override
    {
        return queue ? presentation->Clone(value) : MF_E_SHUTDOWN;
    }
    STDMETHODIMP Start(IMFPresentationDescriptor* descriptor, const GUID* format, const PROPVARIANT* position) override
    {
        if (!descriptor || !position) return E_INVALIDARG;
        if (format && *format != GUID_NULL) return MF_E_UNSUPPORTED_TIME_FORMAT;
        std::lock_guard<std::mutex> lock(gate);
        if (!queue) return MF_E_SHUTDOWN;
        BOOL selected = FALSE;
        ComPtr<IMFStreamDescriptor> chosen;
        TRY(descriptor->GetStreamDescriptorByIndex(0, &selected, &chosen));
        if (selected)
        {
            ComPtr<IUnknown> unknown;
            TRY(static_cast<IMFMediaStream2*>(stream.Get())->QueryInterface(IID_PPV_ARGS(&unknown)));
            TRY(queue->QueueEventParamUnk(seen ? MEUpdatedStream : MENewStream, GUID_NULL, S_OK, unknown.Get()));
            seen = true;
            TRY(stream->Start());
        }
        PROPVARIANT time;
        InitPropVariantFromTime(&time);
        return queue->QueueEventParamVar(MESourceStarted, GUID_NULL, S_OK, &time);
    }
    static void InitPropVariantFromTime(PROPVARIANT* value)
    {
        PropVariantInit(value);
        value->vt = VT_I8;
        value->hVal.QuadPart = MFGetSystemTime();
    }
    STDMETHODIMP Stop() override
    {
        std::lock_guard<std::mutex> lock(gate);
        if (!queue) return MF_E_SHUTDOWN;
        stream->Stop();
        TRY(stream->Stopped());
        return queue->QueueEventParamVar(MESourceStopped, GUID_NULL, S_OK, nullptr);
    }
    STDMETHODIMP Pause() override { return MF_E_INVALID_STATE_TRANSITION; }
    STDMETHODIMP Shutdown() override
    {
        std::lock_guard<std::mutex> lock(gate);
        if (!queue) return MF_E_SHUTDOWN;
        stream->Shutdown();
        queue->Shutdown();
        queue.Reset();
        return S_OK;
    }
    STDMETHODIMP GetSourceAttributes(IMFAttributes** value) override { return queue ? attributes.CopyTo(value) : MF_E_SHUTDOWN; }
    STDMETHODIMP GetStreamAttributes(DWORD id, IMFAttributes** value) override
    {
        if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
        *value = stream->Attributes();
        (*value)->AddRef();
        return S_OK;
    }
    STDMETHODIMP SetD3DManager(IUnknown*) override { return S_OK; } // Pictures are drawn in memory
    STDMETHODIMP SetMediaType(DWORD, IMFMediaType*) override { return S_OK; } // There is one type
    STDMETHODIMP GetService(REFGUID, REFIID, LPVOID*) override { return MF_E_UNSUPPORTED_SERVICE; }
};

// Windows creates this one. Its attributes become the source's.
class CameraActivate : public RuntimeClass<RuntimeClassFlags<ClassicCom>, ChainInterfaces<IMFActivate, IMFAttributes>>
{
    ComPtr<IMFAttributes> store;
    ComPtr<IMFMediaSource2> source;
    int camera = 1;
public:
    HRESULT RuntimeClassInitialize(int number) { camera = number; return MFCreateAttributes(&store, 4); }

    STDMETHODIMP ActivateObject(REFIID id, void** value) override
    {
        if (!source)
        {
            ComPtr<CameraSource> made;
            TRY(MakeAndInitialize<CameraSource>(&made, store.Get(), camera));
            TRY(made.As(&source));
        }
        return source->QueryInterface(id, value);
    }
    STDMETHODIMP ShutdownObject() override { return S_OK; }
    STDMETHODIMP DetachObject() override { source.Reset(); return S_OK; }

    STDMETHODIMP GetItem(REFGUID k, PROPVARIANT* v) override { return store->GetItem(k, v); }
    STDMETHODIMP GetItemType(REFGUID k, MF_ATTRIBUTE_TYPE* v) override { return store->GetItemType(k, v); }
    STDMETHODIMP CompareItem(REFGUID k, REFPROPVARIANT v, BOOL* r) override { return store->CompareItem(k, v, r); }
    STDMETHODIMP Compare(IMFAttributes* a, MF_ATTRIBUTES_MATCH_TYPE t, BOOL* r) override { return store->Compare(a, t, r); }
    STDMETHODIMP GetUINT32(REFGUID k, UINT32* v) override { return store->GetUINT32(k, v); }
    STDMETHODIMP GetUINT64(REFGUID k, UINT64* v) override { return store->GetUINT64(k, v); }
    STDMETHODIMP GetDouble(REFGUID k, double* v) override { return store->GetDouble(k, v); }
    STDMETHODIMP GetGUID(REFGUID k, GUID* v) override { return store->GetGUID(k, v); }
    STDMETHODIMP GetStringLength(REFGUID k, UINT32* v) override { return store->GetStringLength(k, v); }
    STDMETHODIMP GetString(REFGUID k, LPWSTR v, UINT32 n, UINT32* r) override { return store->GetString(k, v, n, r); }
    STDMETHODIMP GetAllocatedString(REFGUID k, LPWSTR* v, UINT32* n) override { return store->GetAllocatedString(k, v, n); }
    STDMETHODIMP GetBlobSize(REFGUID k, UINT32* v) override { return store->GetBlobSize(k, v); }
    STDMETHODIMP GetBlob(REFGUID k, UINT8* v, UINT32 n, UINT32* r) override { return store->GetBlob(k, v, n, r); }
    STDMETHODIMP GetAllocatedBlob(REFGUID k, UINT8** v, UINT32* n) override { return store->GetAllocatedBlob(k, v, n); }
    STDMETHODIMP GetUnknown(REFGUID k, REFIID i, LPVOID* v) override { return store->GetUnknown(k, i, v); }
    STDMETHODIMP SetItem(REFGUID k, REFPROPVARIANT v) override { return store->SetItem(k, v); }
    STDMETHODIMP DeleteItem(REFGUID k) override { return store->DeleteItem(k); }
    STDMETHODIMP DeleteAllItems() override { return store->DeleteAllItems(); }
    STDMETHODIMP SetUINT32(REFGUID k, UINT32 v) override { return store->SetUINT32(k, v); }
    STDMETHODIMP SetUINT64(REFGUID k, UINT64 v) override { return store->SetUINT64(k, v); }
    STDMETHODIMP SetDouble(REFGUID k, double v) override { return store->SetDouble(k, v); }
    STDMETHODIMP SetGUID(REFGUID k, REFGUID v) override { return store->SetGUID(k, v); }
    STDMETHODIMP SetString(REFGUID k, LPCWSTR v) override { return store->SetString(k, v); }
    STDMETHODIMP SetBlob(REFGUID k, const UINT8* v, UINT32 n) override { return store->SetBlob(k, v, n); }
    STDMETHODIMP SetUnknown(REFGUID k, IUnknown* v) override { return store->SetUnknown(k, v); }
    STDMETHODIMP LockStore() override { return store->LockStore(); }
    STDMETHODIMP UnlockStore() override { return store->UnlockStore(); }
    STDMETHODIMP GetCount(UINT32* v) override { return store->GetCount(v); }
    STDMETHODIMP GetItemByIndex(UINT32 i, GUID* k, PROPVARIANT* v) override { return store->GetItemByIndex(i, k, v); }
    STDMETHODIMP CopyAllItems(IMFAttributes* v) override { return store->CopyAllItems(v); }
};

class CameraFactory : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IClassFactory>
{
    int camera = 1;
public:
    HRESULT RuntimeClassInitialize(int number) { camera = number; return S_OK; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID id, void** value) override
    {
        if (outer) return CLASS_E_NOAGGREGATION;
        ComPtr<CameraActivate> made;
        TRY(MakeAndInitialize<CameraActivate>(&made, camera));
        return made.CopyTo(id, value);
    }
    STDMETHODIMP LockServer(BOOL) override { return S_OK; }
};

STDAPI DllGetClassObject(REFCLSID clsid, REFIID id, void** value)
{
    int camera = clsid == CLSID_Camera1 ? 1 : clsid == CLSID_Camera2 ? 2 : 0;
    if (!camera) return CLASS_E_CLASSNOTAVAILABLE;
    ComPtr<CameraFactory> factory;
    TRY(MakeAndInitialize<CameraFactory>(&factory, camera));
    return factory.CopyTo(id, value);
}

STDAPI DllCanUnloadNow() { return S_FALSE; }

#else

static int Fail(const char* step, HRESULT result)
{
    printf("FAIL %s: 0x%08lX\n", step, result);
    fflush(stdout);
    return 1;
}

static HRESULT Register(REFCLSID clsid, const wchar_t* dll)
{
    wchar_t id[40], key[160];
    StringFromGUID2(clsid, id, 40);
    swprintf_s(key, L"Software\\Classes\\CLSID\\%s\\InprocServer32", id);
    LSTATUS status = RegSetKeyValueW(HKEY_LOCAL_MACHINE, key, nullptr, REG_SZ, dll, (DWORD)(wcslen(dll) + 1) * 2);
    if (!status) status = RegSetKeyValueW(HKEY_LOCAL_MACHINE, key, L"ThreadingModel", REG_SZ, L"Both", 10);
    return HRESULT_FROM_WIN32(status);
}

int wmain(int count, wchar_t** args)
{
    if (count != 2) return 2;
    HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(result)) return Fail("COM", result);
    if (FAILED(result = MFStartup(MF_VERSION))) return Fail("MFStartup", result);
    BOOL supported = FALSE;
    result = MFIsVirtualCameraTypeSupported(MFVirtualCameraType_SoftwareCameraSource, &supported);
    printf("MFIsVirtualCameraTypeSupported 0x%08lX supported=%d\n", result, supported);
    ComPtr<IMFVirtualCamera> cameras[2];
    const GUID ids[2] = { CLSID_Camera1, CLSID_Camera2 };
    const wchar_t* names[2] = { L"Trial camera", L"Second trial camera" };
    for (int i = 0; i < 2; i++)
    {
        wchar_t id[40];
        StringFromGUID2(ids[i], id, 40);
        if (FAILED(result = Register(ids[i], args[1]))) return Fail("register", result);
        result = MFCreateVirtualCamera(MFVirtualCameraType_SoftwareCameraSource, MFVirtualCameraLifetime_Session,
            MFVirtualCameraAccess_CurrentUser, names[i], id, nullptr, 0, &cameras[i]);
        if (FAILED(result)) return Fail("MFCreateVirtualCamera", result);
        if (FAILED(result = cameras[i]->Start(nullptr))) return Fail("IMFVirtualCamera::Start", result);
        printf("camera %d ready\n", i + 1);
        fflush(stdout);
    }
    while (getchar() != EOF) { }
    for (auto& camera : cameras) { camera->Remove(); camera->Shutdown(); }
    MFShutdown();
    return 0;
}

#endif
