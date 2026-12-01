/* Isolated test stand-in for ART_SCOPE.dll. Not for the acquisition PC. */
#include <string.h>
#ifdef _WIN32
#define EXPORT __declspec(dllexport) __stdcall
__declspec(dllimport) void __stdcall Sleep(unsigned long);
__declspec(dllimport) unsigned long __stdcall GetEnvironmentVariableA(const char*,char*,unsigned long);
#else
#define EXPORT
#endif

typedef struct Task {
    int live;
    char name[64];
    int samples;
    int channels;
    int fetched;
    int fetchAttempts;
    double refPercent;
    int prepared;
    int started;
    int manualTrigger;
    volatile int softwareTriggered;
    int softwareSends;
} Task;

typedef struct WfmInfo {
    double fLsbs[8];
    double rangevalue[8];
    unsigned int wMaxLSB;
    int triggerMode;
    unsigned int actualSamples;
    unsigned int avail;
    int channelCount;
} WfmInfo;

typedef struct EepInfo {
    unsigned int dll;
    unsigned int sys;
    unsigned int firmware;
    unsigned int caled;
    unsigned long long calDate;
    unsigned int server;
    unsigned char reserved[36];
} EepInfo;

#pragma pack(push, 4)
typedef struct StatusAd {
    int ad;
    int trigger;
    int complete;
    int ahead;
    int overflow;
    int trigCount;
    unsigned long long canRead;
    unsigned long long saved;
} StatusAd;
#pragma pack(pop)

static Task tasks[32];

static int name_has(const char* name, const char* part) {
    return name && part && strstr(name, part) != 0;
}

static int channel_count(const char* list) {
    int count = 0;
    int i;
    if (!list || !list[0]) return 0;
    count = 1;
    for (i = 0; list[i]; i++) {
        if (list[i] == ',') count++;
    }
    return count;
}

static Task* task_of(void* handle) {
    int index = (int)(size_t)handle;
    if (index <= 0 || index >= 32 || !tasks[index].live) return 0;
    return &tasks[index];
}

EXPORT int ArtScope_init(const char* name, void** handle) {
    int i;
    if (!handle) return -1;
    *handle = 0;
    if (name && strncmp(name,"Dev",3)==0) {
        char flag[8];
        if (GetEnvironmentVariableA("ARTCAPTURE_TEST_DISCOVERY_ALIAS_ONLY",flag,sizeof(flag)) && strcmp(flag,"1")==0) return -200220;
    }
    if (name_has(name, "DEVICE_BUSY")) return -200481;
    if (!name || name_has(name, "FAILINIT")) return -200220;
    for (i = 1; i < 32; i++) {
        if (!tasks[i].live) {
            memset(&tasks[i], 0, sizeof(Task));
            tasks[i].live = 1;
            strncpy(tasks[i].name, name, 63);
            tasks[i].samples = 4;
            tasks[i].channels = 1;
            *handle = (void*)(size_t)i;
            return 0;
        }
    }
    return -1;
}

EXPORT int ArtScope_ConfigureAcquisitionMode(void* handle, int mode) {
    (void)mode;
    return task_of(handle) ? 0 : -1;
}

EXPORT int ArtScope_ConfigureVertical(void* handle, const char* channels, int rangeCode, int offset, int coupling, int probe, unsigned short enabled) {
    Task* task = task_of(handle);
    (void)rangeCode; (void)offset; (void)coupling; (void)probe; (void)enabled;
    if (!task) return -1;
    task->channels = channel_count(channels);
    return task->channels > 0 ? 0 : -1;
}

EXPORT int ArtScope_ConfigureHorizontalTiming(void* handle, double rate, int recordLength, double refPosition) {
    Task* task = task_of(handle);
    (void)rate; (void)refPosition;
    if (!task || recordLength <= 0) return -1;
    if (name_has(task->name, "BAD_TIMING")) return -200210;
    task->samples = recordLength;
    task->refPercent = refPosition;
    return 0;
}

EXPORT int ArtScope_ConfigureTriggerSyncSrc(void* handle, const char* source) {
    (void)source;
    return task_of(handle) ? 0 : -1;
}

EXPORT int ArtScope_ConfigureTriggerEdge(void* handle, const char* source, double level, int slope, int coupling, int count, int sensitivity) {
    (void)source; (void)level; (void)slope; (void)coupling; (void)count; (void)sensitivity;
    return task_of(handle) ? 0 : -1;
}

EXPORT int ArtScope_ConfigureTriggerDigital(void* handle, const char* source, int slope, int count, int sensitivity) {
    (void)slope; (void)count; (void)sensitivity;
    if (!source || strcmp(source, "VAL_TRIGGER_PFI") != 0) return -200205;
    return task_of(handle) ? 0 : -1;
}

EXPORT int ArtScope_ConfigureTriggerSoftWare(void* handle, int bAuto) {
    Task* task = task_of(handle);
    if (!task) return -1;
    task->manualTrigger = bAuto == 0;
    return 0;
}

EXPORT int ArtScope_ConfigureTriggerSoftWareEx(void* handle, int triggerCount, int bAuto) {
    if (triggerCount != 1) return -200215;
    return ArtScope_ConfigureTriggerSoftWare(handle, bAuto);
}

EXPORT int ArtScope_SendSoftwareTrigger(void* handle) {
    Task* task = task_of(handle);
    if (!task || !task->started || !task->manualTrigger || name_has(task->name, "FAIL_SOFT_SEND")) return -200215;
    if (name_has(task->name, "SOFT_ERROR_RETRY") && ++task->softwareSends == 1) return -200215;
    if (name_has(task->name, "SOFT_RETRY") && ++task->softwareSends == 1) return 0;
    task->softwareTriggered = 1;
    return 0;
}

EXPORT int ArtScope_ConfigureClock(void* handle, const char* source, int division, int masterEnabled) {
    (void)source; (void)division; (void)masterEnabled;
    return task_of(handle) ? 0 : -1;
}

EXPORT int ArtScope_ActualNumWfms(void* handle, unsigned int* count) {
    Task* task = task_of(handle);
    if (!task || !count) return -1;
    if (name_has(task->name, "FAILQUERY")) return -1;
    if (name_has(task->name, "ONEBUF")) { *count = 1; return 0; }
    *count = (unsigned int)task->channels;
    return 0;
}

EXPORT int ArtScope_InitiateAcquisition(void* handle) {
    Task* task = task_of(handle);
    if (!task || task->prepared) return -1;
    task->prepared = 1;
    return 0;
}

EXPORT int ArtScope_ActualRecordLength(void* handle, unsigned int* length) {
    Task* task = task_of(handle);
    if (!task || !length) return -1;
    if (name_has(task->name, "DMA")) {
        *length = (unsigned int)((task->samples + 7) / 8 * 8);
        if (name_has(task->name, "UNSTABLE") && task->samples % 8 == 0) *length += 8;
    } else {
        *length = (unsigned int)task->samples;
    }
    return 0;
}

EXPORT int ArtScope_StartAcquisition(void* handle) {
    Task* task = task_of(handle);
    if (!task) return -1;
    task->started = 1;
    task->softwareTriggered = 0;
    task->softwareSends = 0;
    return 0;
}

EXPORT int ArtScope_FetchVoltage(void* handle, double timeout, unsigned int numSamples, double* buffer, WfmInfo* info) {
    Task* task = task_of(handle);
    unsigned int c, i;
    (void)timeout;
    if (!task || !buffer || !info) return -1;
    if (name_has(task->name, "FAILFETCH")) return -1;
    if (task->manualTrigger && !task->softwareTriggered) return -200299;
    if (name_has(task->name, "READBACK_STALL")) return -200299;
    if ((name_has(task->name, "RETRY_FETCH") || name_has(task->name, "READBACK_RETRY_OK")) &&
        ++task->fetchAttempts <= 2) return -200299;
    if (name_has(task->name, "DMA")) {
        unsigned int expected;
        if (ArtScope_ActualRecordLength(handle, &expected) < 0 || numSamples != expected) return -9101;
        if (name_has(task->name, "MIDDLE") && (task->samples != 8 || task->refPercent != 25.0)) return -9102;
    }
    if (name_has(task->name, "SLOW")) Sleep(1500);
    if (numSamples == 0 || task->channels <= 0) {
        info->actualSamples = 0;
        info->channelCount = 0;
        return 0;
    }
    for (c = 0; c < (unsigned int)task->channels; c++) {
        for (i = 0; i < numSamples; i++) {
            double value = name_has(task->name, "ZERO") ? 0.0 : ((c == 0 ? 125.0 : -40.0) + (double)i);
            if (c == 1 && i == 2) {
                unsigned long long nonfinite = 0;
                if (name_has(task->name, "NAN_VOLTAGE")) nonfinite = 0x7ff8000000000000ULL;
                if (name_has(task->name, "INF_VOLTAGE")) nonfinite = 0x7ff0000000000000ULL;
                if (nonfinite) memcpy(&value, &nonfinite, sizeof(value));
            }
            buffer[i * task->channels + c] = value;
        }
    }
    info->actualSamples = name_has(task->name, "SHORT") && numSamples > 1 ? numSamples - 1 : numSamples;
    info->channelCount = name_has(task->name, "ONEBUF") ? task->channels : task->channels;
    info->wMaxLSB = 0;
    task->fetched = 1;
    info->triggerMode = 0;
    info->avail = numSamples;
    if (name_has(task->name, "READBACK_RETRY_OK") && task->fetchAttempts != 3) return -1;
    return name_has(task->name, "POSITIVE_FETCH") ? 1 : 0;
}

EXPORT int ArtScope_AcquisitionStatus(void* handle, StatusAd* status) {
    Task* task = task_of(handle);
    if (!task || !status) return -1;
    if (name_has(task->name, "FAILSTATUS")) return -1;
    memset(status, 0, sizeof(StatusAd));
    status->ad = name_has(task->name, "NOTRIG") ? 0 : 1;
    status->trigger = name_has(task->name, "NOTRIG") ? 0 : 1;
    if (task->manualTrigger)
        status->trigger = task->started && task->softwareTriggered;
    status->complete = status->trigger;
    if (name_has(task->name, "COMPLETE_ONLY")) {
        status->trigger = 0;
        status->trigCount = 1;
        status->canRead = (unsigned int)task->samples;
    }
    status->overflow = name_has(task->name, "OVR_BEFORE") ||
                       (task->fetched && name_has(task->name, "OVR_AFTER"));
    return 0;
}

EXPORT int ArtScope_StopAcquisition(void* handle) {
    Task* task = task_of(handle);
    if (!task) return -1;
    task->started = 0;
    return 0;
}

EXPORT int ArtScope_ReleaseAcquisition(void* handle) {
    Task* task = task_of(handle);
    if (!task || !task->prepared) return -1;
    task->prepared = 0;
    task->channels = 0;
    return 0;
}

EXPORT int ArtScope_Close(void* handle) {
    Task* task = task_of(handle);
    if (!task) return -1;
    task->live = 0;
    return 0;
}

EXPORT int ArtScope_GetDeviceEEPInfo(const char* name, EepInfo* info) {
    static int cold_reads;
    static int refresh_reads;
    static int alias_reads;
    if (!info) return 0;
    if (name_has(name, "EEP_PARTIAL_DLL")) {
        info->sys = 261104002;
        info->firmware = 3210607;
        return 0;
    }
    memset(info, 0, sizeof(EepInfo));
    if (name_has(name, "EEP_NEEDS_AUTH")) {
        char flag[8];
        if (!GetEnvironmentVariableA("ARTCAPTURE_TEST_DISCOVERY_GRANTED",flag,sizeof(flag)) || strcmp(flag,"1") != 0) return 0;
    }
    if (name_has(name, "EEP_NOTREADY") || (name_has(name,"EEP_NEW_ALIAS") && alias_reads++ == 0) ||
        (name_has(name, "EEP_COLD") && cold_reads++ == 0) ||
        (name_has(name, "EEP_AFTER_REFRESH") && refresh_reads++ < 2)) return 0;
    info->sys = 261104002;
    info->firmware = name_has(name,"Dev3") ? 3210607 : (name_has(name,"Dev4") || name_has(name,"Dev5")) ? 3261008 : 3261118;
    return 0;
}
