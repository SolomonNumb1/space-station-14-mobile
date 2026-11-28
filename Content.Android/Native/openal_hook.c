#include <dlfcn.h>
#include <stdint.h>
#include <string.h>

typedef int (*ss14_mic_cb_t)(void);
typedef void* (*alc_capture_open_t)(const char*, uint32_t, int, int);
typedef void* (*alc_get_proc_t)(void*, const char*);

static volatile ss14_mic_cb_t g_mic_cb = NULL;
static void* g_real_openal = NULL;
static alc_capture_open_t g_real_capture_open = NULL;
static alc_get_proc_t g_real_get_proc = NULL;

static void ensure_loaded(void)
{
    if (g_real_openal != NULL)
        return;

    void* h = dlopen("libopenal.so", RTLD_LAZY | RTLD_NOLOAD);
    if (!h)
        h = dlopen("libopenal.so", RTLD_LAZY);

    g_real_openal = h;
    if (h)
    {
        g_real_capture_open = (alc_capture_open_t)dlsym(h, "alcCaptureOpenDevice");
        g_real_get_proc = (alc_get_proc_t)dlsym(h, "alcGetProcAddress");
    }
}

void ss14_set_mic_cb(ss14_mic_cb_t cb)
{
    g_mic_cb = cb;
}

void* alcCaptureOpenDevice(const char* devicename, uint32_t frequency, int format, int buffersize)
{
    ensure_loaded();
    ss14_mic_cb_t cb = g_mic_cb;
    if (cb != NULL && !cb())
        return NULL;

    return g_real_capture_open ? g_real_capture_open(devicename, frequency, format, buffersize) : NULL;
}

void* alcGetProcAddress(void* device, const char* funcname)
{
    ensure_loaded();
    if (funcname && strcmp(funcname, "alcCaptureOpenDevice") == 0)
        return (void*)&alcCaptureOpenDevice;

    return g_real_get_proc ? g_real_get_proc(device, funcname) : NULL;
}
