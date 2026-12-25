// The part of Witnix that has to be native on macOS, behind a small C interface (Native.cs):
// Core Audio (devices, microphones, process taps, which apps use audio), playback, window titles
// and call controls (Accessibility), screenshots (ScreenCaptureKit), Keychain, Trash, hot key.
// Lists go out as JSON; strings returned are freed by the caller with wx_free.

#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#import <AudioToolbox/AudioToolbox.h>
#import <AVFoundation/AVFoundation.h>
#import <Carbon/Carbon.h>
#import <CoreAudio/CoreAudio.h>
#import <CoreAudio/CATapDescription.h>
#import <CoreAudio/AudioHardwareTapping.h>
#import <ScreenCaptureKit/ScreenCaptureKit.h>
#import <Security/Security.h>
#import <dlfcn.h>
#import <libproc.h>
#import <stdatomic.h>

#define WX __attribute__((visibility("default")))

static char *copyString(NSString *s) { return s ? strdup(s.UTF8String) : NULL; }

static char *json(id value) {
    NSData *d = [NSJSONSerialization dataWithJSONObject:value options:0 error:nil];
    return copyString([[NSString alloc] initWithData:d encoding:NSUTF8StringEncoding]);
}

static void setError(char **error, NSString *text) { if (error) *error = copyString(text); }

static NSString *status(OSStatus s) {
    char c[5] = { (char)(s >> 24), (char)(s >> 16), (char)(s >> 8), (char)s, 0 };
    BOOL text = YES;
    for (int i = 0; i < 4; i++) text = text && c[i] >= 32 && c[i] < 127;
    return text ? [NSString stringWithFormat:@"'%s'", c] : [NSString stringWithFormat:@"%d", (int)s];
}

WX void wx_free(void *p) { free(p); }

// ---- Core Audio objects ----

static AudioObjectPropertyAddress at(AudioObjectPropertySelector selector, AudioObjectPropertyScope scope) {
    return (AudioObjectPropertyAddress){ selector, scope, kAudioObjectPropertyElementMain };
}

static NSString *stringOf(AudioObjectID object, AudioObjectPropertySelector selector) {
    AudioObjectPropertyAddress a = at(selector, kAudioObjectPropertyScopeGlobal);
    CFStringRef value = NULL;
    UInt32 size = sizeof value;
    return AudioObjectGetPropertyData(object, &a, 0, NULL, &size, &value) == noErr && value ? CFBridgingRelease(value) : nil;
}

static UInt32 numberOf(AudioObjectID object, AudioObjectPropertySelector selector, AudioObjectPropertyScope scope) {
    AudioObjectPropertyAddress a = at(selector, scope);
    UInt32 value = 0, size = sizeof value;
    return AudioObjectGetPropertyData(object, &a, 0, NULL, &size, &value) == noErr ? value : 0;
}

static NSArray<NSNumber *> *objectsOf(AudioObjectID object, AudioObjectPropertySelector selector, AudioObjectPropertyScope scope) {
    AudioObjectPropertyAddress a = at(selector, scope);
    UInt32 size = 0;
    if (AudioObjectGetPropertyDataSize(object, &a, 0, NULL, &size) != noErr || size == 0) return @[];
    NSMutableData *data = [NSMutableData dataWithLength:size];
    if (AudioObjectGetPropertyData(object, &a, 0, NULL, &size, data.mutableBytes) != noErr) return @[];
    NSMutableArray *ids = [NSMutableArray array];
    const AudioObjectID *p = data.bytes;
    for (UInt32 i = 0; i < size / sizeof(AudioObjectID); i++) [ids addObject:@(p[i])];
    return ids;
}

static AudioObjectPropertyScope scopeOf(int capture) { return capture ? kAudioObjectPropertyScopeInput : kAudioObjectPropertyScopeOutput; }

static AudioObjectID defaultDevice(int capture) {
    return numberOf(kAudioObjectSystemObject, capture ? kAudioHardwarePropertyDefaultInputDevice : kAudioHardwarePropertyDefaultOutputDevice,
                    kAudioObjectPropertyScopeGlobal);
}

static AudioObjectID deviceWithUid(NSString *uid, int capture) {
    if (!uid) return defaultDevice(capture);
    for (NSNumber *d in objectsOf(kAudioObjectSystemObject, kAudioHardwarePropertyDevices, kAudioObjectPropertyScopeGlobal))
        if ([stringOf(d.unsignedIntValue, kAudioDevicePropertyDeviceUID) isEqualToString:uid]
            && objectsOf(d.unsignedIntValue, kAudioDevicePropertyStreams, scopeOf(capture)).count > 0) return d.unsignedIntValue;
    return kAudioObjectUnknown;
}

/// [{id, name, default}]: the input (capture) or output devices.
WX char *wx_devices(int capture) {
    @autoreleasepool {
        AudioObjectID def = defaultDevice(capture);
        NSMutableArray *out = [NSMutableArray array];
        for (NSNumber *n in objectsOf(kAudioObjectSystemObject, kAudioHardwarePropertyDevices, kAudioObjectPropertyScopeGlobal)) {
            AudioObjectID d = n.unsignedIntValue;
            if (objectsOf(d, kAudioDevicePropertyStreams, scopeOf(capture)).count == 0) continue;
            if (numberOf(d, kAudioDevicePropertyIsHidden, kAudioObjectPropertyScopeGlobal)) continue;
            NSString *uid = stringOf(d, kAudioDevicePropertyDeviceUID);
            if (!uid) continue;
            [out addObject:@{ @"id": uid, @"name": stringOf(d, kAudioObjectPropertyName) ?: uid, @"default": @(d == def) }];
        }
        return json(out);
    }
}

WX char *wx_default_device(int capture) {
    @autoreleasepool {
        AudioObjectID d = defaultDevice(capture);
        return d == kAudioObjectUnknown ? NULL : copyString(stringOf(d, kAudioDevicePropertyDeviceUID));
    }
}

// ---- which app a process belongs to ----

/// The process answerable for this one (a browser's audio helper -> the browser); itself when unknown.
static pid_t responsible(pid_t pid) {
    static pid_t (*of)(pid_t);
    static dispatch_once_t once;
    dispatch_once(&once, ^{ of = dlsym(RTLD_DEFAULT, "responsibility_get_pid_responsible_for_pid"); });
    pid_t r = of ? of(pid) : pid;
    return r > 0 ? r : pid;
}

/// The outermost .app a process runs from: helpers live inside their app's bundle.
static NSBundle *appOf(pid_t pid) {
    char path[PROC_PIDPATHINFO_MAXSIZE];
    if (proc_pidpath(pid, path, sizeof path) <= 0) return nil;
    NSArray<NSString *> *parts = @(path).pathComponents;
    for (NSUInteger i = 0; i < parts.count; i++)
        if ([parts[i].pathExtension isEqualToString:@"app"])
            return [NSBundle bundleWithPath:[NSString pathWithComponents:[parts subarrayWithRange:NSMakeRange(0, i + 1)]]];
    return nil;
}

static NSBundle *owner(pid_t pid) {
    NSBundle *own = appOf(pid);
    // Safari's audio is played by a WebKit process outside Safari.app
    return own ?: appOf(responsible(pid));
}

static NSString *appName(NSBundle *b) {
    return [b objectForInfoDictionaryKey:@"CFBundleDisplayName"] ?: [b objectForInfoDictionaryKey:@"CFBundleName"]
        ?: b.bundlePath.lastPathComponent.stringByDeletingPathExtension;
}

static NSArray *uidsOf(AudioObjectID process, int capture) {
    NSMutableArray *uids = [NSMutableArray array];
    for (NSNumber *d in objectsOf(process, kAudioProcessPropertyDevices, scopeOf(capture))) {
        NSString *uid = stringOf(d.unsignedIntValue, kAudioDevicePropertyDeviceUID);
        if (uid) [uids addObject:uid];
    }
    return uids;
}

/// [{pid, bundle, name, input, output, inputs, outputs}]: the processes known to Core Audio that
/// belong to an app, whether each is capturing and playing now, and on which devices.
WX char *wx_audio_processes(void) {
    @autoreleasepool {
        NSMutableArray *out = [NSMutableArray array];
        for (NSNumber *n in objectsOf(kAudioObjectSystemObject, kAudioHardwarePropertyProcessObjectList, kAudioObjectPropertyScopeGlobal)) {
            AudioObjectID p = n.unsignedIntValue;
            pid_t pid = (pid_t)numberOf(p, kAudioProcessPropertyPID, kAudioObjectPropertyScopeGlobal);
            NSBundle *app = pid > 0 ? owner(pid) : nil;
            if (!app.bundleIdentifier) continue;
            BOOL input = numberOf(p, kAudioProcessPropertyIsRunningInput, kAudioObjectPropertyScopeGlobal) != 0;
            BOOL output = numberOf(p, kAudioProcessPropertyIsRunningOutput, kAudioObjectPropertyScopeGlobal) != 0;
            [out addObject:@{ @"pid": @(pid), @"bundle": app.bundleIdentifier, @"name": appName(app), @"input": @(input), @"output": @(output),
                              @"inputs": input ? uidsOf(p, 1) : @[], @"outputs": output ? uidsOf(p, 0) : @[] }];
        }
        return json(out);
    }
}

// ---- capture ----

/// Mono float samples, from Core Audio's own thread.
typedef void (*wx_samples)(void *context, const float *samples, int frames);

typedef struct {
    AudioObjectID device, aggregate, tap;
    AudioObjectID clock;   // whose rate the samples come at
    double nominal;        // that rate, when it was opened
    AudioDeviceIOProcID proc;
    double rate;
    wx_samples callback;
    void *context;
    dispatch_queue_t queue;
    float *mono;
    UInt32 capacity;
} Capture;

/// Every channel of every buffer averaged into one (what devices deliver is float32). Of a tap's
/// aggregate only the last buffer, which is the tap's: the ones before it would be the microphone
/// of the output device (a headset), and the user's voice does not belong in this track.
static void deliver(Capture *c, const AudioBufferList *in) {
    if (!in || in->mNumberBuffers == 0) return;
    UInt32 first = c->tap != kAudioObjectUnknown ? in->mNumberBuffers - 1 : 0;
    UInt32 frames = 0, channels = 0;
    for (UInt32 b = first; b < in->mNumberBuffers; b++) {
        const AudioBuffer *buffer = &in->mBuffers[b];
        if (!buffer->mData || buffer->mNumberChannels == 0) continue;
        UInt32 n = buffer->mDataByteSize / (sizeof(float) * buffer->mNumberChannels);
        frames = frames == 0 ? n : MIN(frames, n);
        channels += buffer->mNumberChannels;
    }
    if (frames == 0) return;
    if (frames > c->capacity) {
        c->mono = realloc(c->mono, frames * sizeof(float));
        c->capacity = frames;
    }
    memset(c->mono, 0, frames * sizeof(float));
    for (UInt32 b = first; b < in->mNumberBuffers; b++) {
        const AudioBuffer *buffer = &in->mBuffers[b];
        const float *p = buffer->mData;
        if (!p || buffer->mNumberChannels == 0) continue;
        for (UInt32 i = 0; i < frames; i++)
            for (UInt32 ch = 0; ch < buffer->mNumberChannels; ch++) c->mono[i] += p[i * buffer->mNumberChannels + ch];
    }
    for (UInt32 i = 0; i < frames; i++) c->mono[i] /= channels;
    c->callback(c->context, c->mono, (int)frames);
}

WX void wx_capture_close(Capture *c) {
    if (!c) return;
    if (c->proc) {
        AudioDeviceStop(c->device, c->proc);
        AudioDeviceDestroyIOProcID(c->device, c->proc);
        dispatch_sync(c->queue, ^{}); // the last callback is over
    }
    if (c->aggregate != kAudioObjectUnknown) AudioHardwareDestroyAggregateDevice(c->aggregate);
    if (c->tap != kAudioObjectUnknown) {
        if (@available(macOS 14.2, *)) AudioHardwareDestroyProcessTap(c->tap);
    }
    free(c->mono);
    c->queue = nil;
    free(c);
}

static Capture *newCapture(wx_samples callback, void *context) {
    Capture *c = calloc(1, sizeof(Capture));
    c->callback = callback;
    c->context = context;
    c->queue = dispatch_queue_create("witnix.capture", dispatch_queue_attr_make_with_qos_class(DISPATCH_QUEUE_SERIAL, QOS_CLASS_USER_INTERACTIVE, 0));
    return c;
}

static double nominalRate(AudioObjectID device) {
    Float64 rate = 0;
    UInt32 size = sizeof rate;
    AudioObjectPropertyAddress a = at(kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal);
    return AudioObjectGetPropertyData(device, &a, 0, NULL, &size, &rate) == noErr ? rate : 0;
}

/// 1 when the device changed its rate since it was opened (Bluetooth headphones do, when a call
/// starts): the samples no longer come at the rate given then.
WX int wx_capture_rate_changed(Capture *c) {
    double now = nominalRate(c->clock);
    return now > 0 && c->nominal > 0 && now != c->nominal;
}

static BOOL startCapture(Capture *c, char **error) {
    c->nominal = nominalRate(c->clock);
    OSStatus s = AudioDeviceCreateIOProcIDWithBlock(&c->proc, c->device, c->queue,
        ^(const AudioTimeStamp *now, const AudioBufferList *in, const AudioTimeStamp *inTime, AudioBufferList *out, const AudioTimeStamp *outTime) {
            deliver(c, in);
        });
    if (s == noErr) s = AudioDeviceStart(c->device, c->proc);
    if (s != noErr) setError(error, [NSString stringWithFormat:@"the device did not start (%@)", status(s)]);
    return s == noErr;
}

/// 1: allowed; 0: denied. Asks, and waits for the answer, when it was never decided.
WX int wx_mic_access(void) {
    @autoreleasepool {
        switch ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio]) {
            case AVAuthorizationStatusAuthorized: return 1;
            case AVAuthorizationStatusNotDetermined: break;
            default: return 0;
        }
        __block BOOL allowed = NO;
        dispatch_semaphore_t answered = dispatch_semaphore_create(0);
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
            allowed = granted;
            dispatch_semaphore_signal(answered);
        }];
        dispatch_semaphore_wait(answered, dispatch_time(DISPATCH_TIME_NOW, 60 * NSEC_PER_SEC));
        return allowed;
    }
}

/// A microphone, started. uid NULL: the default one. uid and name of the device opened go out.
WX Capture *wx_mic_open(const char *uid, wx_samples callback, void *context, double *rate, char **openedUid, char **name, char **error) {
    @autoreleasepool {
        AudioObjectID d = deviceWithUid(uid ? @(uid) : nil, 1);
        if (d == kAudioObjectUnknown) {
            setError(error, @"the microphone is not connected");
            return NULL;
        }
        // the client side of a device is float32 at its nominal rate, whatever the hardware does
        AudioStreamBasicDescription format = { 0 };
        UInt32 size = sizeof format;
        AudioObjectPropertyAddress a = at(kAudioDevicePropertyStreamFormat, kAudioObjectPropertyScopeInput);
        OSStatus s = AudioObjectGetPropertyData(d, &a, 0, NULL, &size, &format);
        if (s != noErr || format.mSampleRate <= 0 || !(format.mFormatFlags & kAudioFormatFlagIsFloat) || format.mBitsPerChannel != 32) {
            setError(error, [NSString stringWithFormat:@"unsupported capture format (%@)", status(s)]);
            return NULL;
        }
        Capture *c = newCapture(callback, context);
        c->device = c->clock = d;
        *rate = c->rate = format.mSampleRate;
        if (!startCapture(c, error)) {
            wx_capture_close(c);
            return NULL;
        }
        *openedUid = copyString(stringOf(d, kAudioDevicePropertyDeviceUID));
        *name = copyString(stringOf(d, kAudioObjectPropertyName));
        return c;
    }
}

/// What processes play, through a process tap (macOS 14.4): those of `pids`; with none, every
/// process, on the output `uid` or, with NULL, on all of them. What is heard does not change.
WX Capture *wx_tap_open(const int *pids, int count, const char *uid, wx_samples callback, void *context, double *rate, char **error) {
    @autoreleasepool {
        if (@available(macOS 14.4, *)) {
            CATapDescription *d;
            if (count > 0) {
                NSMutableArray *objects = [NSMutableArray array];
                AudioObjectPropertyAddress a = at(kAudioHardwarePropertyTranslatePIDToProcessObject, kAudioObjectPropertyScopeGlobal);
                for (int i = 0; i < count; i++) {
                    AudioObjectID object = kAudioObjectUnknown;
                    UInt32 size = sizeof object;
                    pid_t pid = pids[i];
                    if (AudioObjectGetPropertyData(kAudioObjectSystemObject, &a, sizeof pid, &pid, &size, &object) == noErr && object != kAudioObjectUnknown)
                        [objects addObject:@(object)];
                }
                if (objects.count == 0) {
                    setError(error, @"the app has no audio open");
                    return NULL;
                }
                d = [[CATapDescription alloc] initStereoMixdownOfProcesses:objects];
            }
            else if (uid) d = [[CATapDescription alloc] initExcludingProcesses:@[] andDeviceUID:@(uid) withStream:0];
            else d = [[CATapDescription alloc] initStereoGlobalTapButExcludeProcesses:@[]];
            d.name = @"Witnix";
            d.privateTap = YES;
            d.muteBehavior = CATapUnmuted;

            Capture *c = newCapture(callback, context);
            OSStatus s = AudioHardwareCreateProcessTap(d, &c->tap);
            if (s != noErr) {
                setError(error, [NSString stringWithFormat:@"macOS refused to capture the system audio (%@)", status(s)]);
                c->tap = kAudioObjectUnknown;
                wx_capture_close(c);
                return NULL;
            }
            AudioStreamBasicDescription format = { 0 };
            UInt32 size = sizeof format;
            AudioObjectPropertyAddress f = at(kAudioTapPropertyFormat, kAudioObjectPropertyScopeGlobal);
            AudioObjectGetPropertyData(c->tap, &f, 0, NULL, &size, &format);

            // a tap is read through a private aggregate device. The default output is in it for its
            // clock only (a tap on its own has none while nothing plays)
            NSString *output = uid ? @(uid) : stringOf(defaultDevice(0), kAudioDevicePropertyDeviceUID);
            NSMutableDictionary *aggregate = [@{
                @kAudioAggregateDeviceNameKey: @"Witnix",
                @kAudioAggregateDeviceUIDKey: NSUUID.UUID.UUIDString,
                @kAudioAggregateDeviceIsPrivateKey: @YES,
                @kAudioAggregateDeviceIsStackedKey: @NO,
                // not waiting for something to play: silence comes as samples, not as a stream that stalled
                @kAudioAggregateDeviceTapAutoStartKey: @NO,
                @kAudioAggregateDeviceTapListKey: @[@{ @kAudioSubTapUIDKey: d.UUID.UUIDString, @kAudioSubTapDriftCompensationKey: @YES }],
            } mutableCopy];
            if (output) {
                aggregate[@kAudioAggregateDeviceMainSubDeviceKey] = output;
                aggregate[@kAudioAggregateDeviceSubDeviceListKey] = @[@{ @kAudioSubDeviceUIDKey: output }];
            }
            s = AudioHardwareCreateAggregateDevice((__bridge CFDictionaryRef)aggregate, &c->aggregate);
            if (s != noErr) {
                setError(error, [NSString stringWithFormat:@"the system audio could not be opened (%@)", status(s)]);
                c->aggregate = kAudioObjectUnknown;
                wx_capture_close(c);
                return NULL;
            }
            c->device = c->aggregate;
            AudioObjectID main = output ? deviceWithUid(output, 0) : kAudioObjectUnknown;
            c->clock = main != kAudioObjectUnknown ? main : c->aggregate;
            // the aggregate runs at its main device's rate, which is the one the samples come at
            double nominal = nominalRate(c->aggregate);
            if (nominal <= 0) nominal = format.mSampleRate;
            *rate = c->rate = nominal;
            if (nominal <= 0 || !startCapture(c, error)) {
                if (nominal <= 0) setError(error, @"the system audio has no format");
                wx_capture_close(c);
                return NULL;
            }
            return c;
        }
        setError(error, @"capturing the system audio needs macOS 14.4 or later");
        return NULL;
    }
}

// ---- playback ----

/// Fills up to `frames` mono samples; returns how many. 0: the audio ended.
typedef int (*wx_fill)(void *context, float *samples, int frames);
typedef void (*wx_ended)(void *context);

typedef struct {
    AudioQueueRef queue;
    wx_fill fill;
    wx_ended ended;
    void *context;
    atomic_bool finishing, started;
    int frames, queued;
} Player;

static void refill(void *user, AudioQueueRef queue, AudioQueueBufferRef buffer) {
    Player *p = user;
    if (atomic_load(&p->finishing)) return;
    int n = p->fill(p->context, buffer->mAudioData, p->frames);
    if (n <= 0) {
        // plays what is queued, then IsRunning goes to 0. Not before it starts: wx_player_open does it then
        if (!atomic_exchange(&p->finishing, true) && atomic_load(&p->started)) AudioQueueStop(queue, false);
        return;
    }
    buffer->mAudioDataByteSize = (UInt32)(n * sizeof(float));
    p->queued++;
    AudioQueueEnqueueBuffer(queue, buffer, 0, NULL);
}

static void runningChanged(void *user, AudioQueueRef queue, AudioQueuePropertyID property) {
    Player *p = user;
    UInt32 running = 1, size = sizeof running;
    AudioQueueGetProperty(queue, kAudioQueueProperty_IsRunning, &running, &size);
    if (!running && atomic_load(&p->finishing)) p->ended(p->context);
}

WX void wx_player_close(Player *p) {
    if (!p) return;
    if (p->queue) {
        AudioQueueRemovePropertyListener(p->queue, kAudioQueueProperty_IsRunning, runningChanged, p);
        atomic_store(&p->finishing, true);
        AudioQueueStop(p->queue, true);
        AudioQueueDispose(p->queue, true);
    }
    free(p);
}

/// Plays mono float32 on the default output, which it follows when it changes.
WX Player *wx_player_open(double rate, wx_fill fill, wx_ended ended, void *context, char **error) {
    @autoreleasepool {
        Player *p = calloc(1, sizeof(Player));
        p->fill = fill;
        p->ended = ended;
        p->context = context;
        p->frames = (int)(rate / 20); // 50 ms
        AudioStreamBasicDescription f = { .mSampleRate = rate, .mFormatID = kAudioFormatLinearPCM,
            .mFormatFlags = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, .mBytesPerPacket = 4, .mFramesPerPacket = 1,
            .mBytesPerFrame = 4, .mChannelsPerFrame = 1, .mBitsPerChannel = 32 };
        OSStatus s = AudioQueueNewOutput(&f, refill, p, NULL, NULL, 0, &p->queue);
        if (s == noErr) {
            AudioQueueAddPropertyListener(p->queue, kAudioQueueProperty_IsRunning, runningChanged, p);
            for (int i = 0; i < 3 && s == noErr; i++) {
                AudioQueueBufferRef b;
                s = AudioQueueAllocateBuffer(p->queue, (UInt32)(p->frames * sizeof(float)), &b);
                if (s == noErr) refill(p, p->queue, b);
            }
            if (s == noErr && p->queued == 0) {
                ended(context); // from the very end: nothing to play
                return p;
            }
            if (s == noErr) s = AudioQueueStart(p->queue, NULL);
            atomic_store(&p->started, true);
            if (s == noErr && atomic_load(&p->finishing)) AudioQueueStop(p->queue, false);
        }
        if (s != noErr) {
            setError(error, [NSString stringWithFormat:@"the output did not open (%@)", status(s)]);
            wx_player_close(p);
            return NULL;
        }
        return p;
    }
}

// ---- windows ----

extern AXError _AXUIElementGetWindow(AXUIElementRef element, CGWindowID *window);

static id attribute(AXUIElementRef e, CFStringRef name) {
    CFTypeRef value = NULL;
    return AXUIElementCopyAttributeValue(e, name, &value) == kAXErrorSuccess ? CFBridgingRelease(value) : nil;
}

/// Looks for an element by its id in the page (AXDOMIdentifier), breadth first, giving up
/// after `budget` elements or at `deadline`.
static BOOL hasDomId(AXUIElementRef root, NSString *wanted, int budget, CFAbsoluteTime deadline) {
    NSArray *names = @[ @"AXDOMIdentifier", (__bridge NSString *)kAXChildrenAttribute ];
    NSMutableArray *queue = [NSMutableArray arrayWithObject:(__bridge id)root];
    for (NSUInteger i = 0; i < queue.count && i < (NSUInteger)budget && CFAbsoluteTimeGetCurrent() < deadline; i++) {
        CFArrayRef values = NULL;
        if (AXUIElementCopyMultipleAttributeValues((__bridge AXUIElementRef)queue[i], (__bridge CFArrayRef)names, 0, &values) != kAXErrorSuccess) continue;
        NSArray *v = CFBridgingRelease(values);
        if (v.count < 2) continue;
        if ([v[0] isKindOfClass:NSString.class] && [v[0] isEqualToString:wanted]) return YES;
        if ([v[1] isKindOfClass:NSArray.class]) [queue addObjectsFromArray:v[1]];
    }
    return NO;
}

static NSArray *screenWindows(void) {
    return CFBridgingRelease(CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly | kCGWindowListExcludeDesktopElements, kCGNullWindowID)) ?: @[];
}

/// [{id, bundle, title, call}]: the windows of these apps (bundle ids, one a line). call: an element with the
/// id `callElement` is in it; looked for only when one is given. Titles come through Accessibility;
/// without that permission, from the window list (front to back), where they are empty unless
/// Screen Recording is allowed.
WX char *wx_app_windows(const char *bundleIds, const char *callElement) {
    @autoreleasepool {
        NSArray *bundles = [@(bundleIds) componentsSeparatedByString:@"\n"];
        NSMutableArray *out = [NSMutableArray array];
        BOOL trusted = AXIsProcessTrusted();
        for (NSString *bundle in bundles)
            for (NSRunningApplication *app in [NSRunningApplication runningApplicationsWithBundleIdentifier:bundle]) {
                pid_t pid = app.processIdentifier;
                if (!trusted) {
                    for (NSDictionary *w in screenWindows()) {
                        if ([w[(id)kCGWindowOwnerPID] intValue] != pid || [w[(id)kCGWindowLayer] intValue] != 0) continue;
                        NSString *title = w[(id)kCGWindowName];
                        CGRect r;
                        if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)w[(id)kCGWindowBounds], &r) || r.size.width < 200 || r.size.height < 150) continue;
                        [out addObject:@{ @"id": w[(id)kCGWindowNumber], @"bundle": bundle, @"title": title ?: @"", @"call": @NO }];
                    }
                    continue;
                }
                AXUIElementRef element = AXUIElementCreateApplication(pid);
                AXUIElementSetMessagingTimeout(element, 0.5);
                // a Chromium app builds its accessibility tree only when asked to
                if (callElement) AXUIElementSetAttributeValue(element, CFSTR("AXManualAccessibility"), kCFBooleanTrue);
                for (id w in (NSArray *)attribute(element, kAXWindowsAttribute) ?: @[]) {
                    AXUIElementRef window = (__bridge AXUIElementRef)w;
                    NSString *title = attribute(window, kAXTitleAttribute);
                    CGWindowID number = 0;
                    if (_AXUIElementGetWindow(window, &number) != kAXErrorSuccess || number == 0 || title.length == 0) continue;
                    BOOL call = callElement && hasDomId(window, @(callElement), 4000, CFAbsoluteTimeGetCurrent() + 0.7);
                    [out addObject:@{ @"id": @(number), @"bundle": bundle, @"title": title, @"call": @(call) }];
                }
                CFRelease(element);
            }
        return json(out);
    }
}

/// {id, x, y, width, height} of the front window, in points from the main screen's top left; NULL: none.
WX char *wx_front_window(void) {
    @autoreleasepool {
        pid_t front = NSWorkspace.sharedWorkspace.frontmostApplication.processIdentifier;
        for (NSDictionary *w in screenWindows()) {
            if ([w[(id)kCGWindowOwnerPID] intValue] != front || [w[(id)kCGWindowLayer] intValue] != 0) continue;
            CGRect r;
            if (!CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)w[(id)kCGWindowBounds], &r)) continue;
            return json(@{ @"id": w[(id)kCGWindowNumber], @"x": @(r.origin.x), @"y": @(r.origin.y), @"width": @(r.size.width), @"height": @(r.size.height) });
        }
        return NULL;
    }
}

WX int wx_window_bounds(unsigned int window, double *x, double *y, double *width, double *height) {
    @autoreleasepool {
        NSArray *found = CFBridgingRelease(CGWindowListCopyWindowInfo(kCGWindowListOptionIncludingWindow, window));
        CGRect r;
        if (found.count == 0 || !CGRectMakeWithDictionaryRepresentation((__bridge CFDictionaryRef)found[0][(id)kCGWindowBounds], &r)) return 0;
        *x = r.origin.x; *y = r.origin.y; *width = r.size.width; *height = r.size.height;
        return 1;
    }
}

// ---- screenshots ----

static void *pixels(CGImageRef image, int *width, int *height) {
    size_t w = CGImageGetWidth(image), h = CGImageGetHeight(image);
    void *data = calloc(w * h, 4);
    CGColorSpaceRef space = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef context = CGBitmapContextCreate(data, w, h, 8, w * 4, space, (CGBitmapInfo)kCGImageAlphaNoneSkipFirst | kCGBitmapByteOrder32Little);
    CGColorSpaceRelease(space);
    if (!context) {
        free(data);
        return NULL;
    }
    CGContextDrawImage(context, CGRectMake(0, 0, w, h), image);
    CGContextRelease(context);
    for (size_t i = 3; i < w * h * 4; i += 4) ((unsigned char *)data)[i] = 255;
    *width = (int)w;
    *height = (int)h;
    return data;
}

/// B, G, R, A pixels of one window (window != 0), or of the screen with the point (x, y) in it,
/// in points from the main screen's top left. Freed with wx_free. Needs the Screen Recording permission.
WX void *wx_screenshot(unsigned int window, double x, double y, int *width, int *height, char **error) {
    @autoreleasepool {
        if (@available(macOS 14.0, *)) {
            if (!CGPreflightScreenCaptureAccess()) {
                CGRequestScreenCaptureAccess(); // the system's question, once; then it is in System Settings
                setError(error, @"Screen Recording is not allowed for Witnix in System Settings");
                return NULL;
            }
            __block void *result = NULL;
            __block int w = 0, h = 0;
            __block NSString *failure = @"timed out";
            dispatch_semaphore_t done = dispatch_semaphore_create(0);
            [SCShareableContent getShareableContentExcludingDesktopWindows:NO onScreenWindowsOnly:YES completionHandler:^(SCShareableContent *content, NSError *e) {
                SCContentFilter *filter = nil;
                if (window != 0) {
                    for (SCWindow *s in content.windows)
                        if (s.windowID == window) filter = [[SCContentFilter alloc] initWithDesktopIndependentWindow:s];
                }
                else {
                    for (SCDisplay *s in content.displays)
                        if (CGRectContainsPoint(s.frame, CGPointMake(x, y))) filter = [[SCContentFilter alloc] initWithDisplay:s excludingWindows:@[]];
                }
                if (!filter) {
                    failure = e.localizedDescription ?: @"it is not on the screen";
                    dispatch_semaphore_signal(done);
                    return;
                }
                SCStreamConfiguration *c = [SCStreamConfiguration new];
                c.width = (size_t)(filter.contentRect.size.width * filter.pointPixelScale);
                c.height = (size_t)(filter.contentRect.size.height * filter.pointPixelScale);
                c.showsCursor = NO;
                c.ignoreShadowsSingleWindow = YES;
                [SCScreenshotManager captureImageWithFilter:filter configuration:c completionHandler:^(CGImageRef image, NSError *e2) {
                    if (image) result = pixels(image, &w, &h);
                    failure = e2.localizedDescription ?: @"no picture";
                    dispatch_semaphore_signal(done);
                }];
            }];
            if (dispatch_semaphore_wait(done, dispatch_time(DISPATCH_TIME_NOW, 10 * NSEC_PER_SEC)) != 0 || !result) {
                setError(error, failure);
                return NULL;
            }
            *width = w;
            *height = h;
            return result;
        }
        setError(error, @"screenshots need macOS 14 or later");
        return NULL;
    }
}

// ---- permissions ----

/// Bits: 1 microphone, 2 Accessibility, 4 Screen Recording. Asks for nothing. (The system audio's
/// has no public query: without it, a tap delivers silence.)
WX int wx_permissions(void) {
    @autoreleasepool {
        return ([AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] == AVAuthorizationStatusAuthorized ? 1 : 0)
            | (AXIsProcessTrusted() ? 2 : 0) | (CGPreflightScreenCaptureAccess() ? 4 : 0);
    }
}

/// Shows the system's request for Accessibility when it is not allowed.
WX int wx_request_accessibility(void) {
    @autoreleasepool {
        return AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{ (__bridge id)kAXTrustedCheckOptionPrompt: @YES });
    }
}

// ---- Keychain ----

static NSMutableDictionary *item(const char *name) {
    return [@{ (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword, (__bridge id)kSecAttrService: @(name),
               (__bridge id)kSecAttrAccount: NSUserName() } mutableCopy];
}

WX int wx_secret_get(const char *name, char **value) {
    @autoreleasepool {
        NSMutableDictionary *q = item(name);
        q[(__bridge id)kSecReturnData] = @YES;
        CFTypeRef data = NULL;
        OSStatus s = SecItemCopyMatching((__bridge CFDictionaryRef)q, &data);
        if (s == errSecSuccess) *value = copyString([[NSString alloc] initWithData:CFBridgingRelease(data) encoding:NSUTF8StringEncoding]);
        return s;
    }
}

WX int wx_secret_set(const char *name, const char *value) {
    @autoreleasepool {
        NSMutableDictionary *q = item(name);
        NSDictionary *data = @{ (__bridge id)kSecValueData: [@(value) dataUsingEncoding:NSUTF8StringEncoding] };
        OSStatus s = SecItemUpdate((__bridge CFDictionaryRef)q, (__bridge CFDictionaryRef)data);
        if (s != errSecItemNotFound) return s;
        [q addEntriesFromDictionary:data];
        return SecItemAdd((__bridge CFDictionaryRef)q, NULL);
    }
}

WX int wx_secret_delete(const char *name) {
    @autoreleasepool {
        OSStatus s = SecItemDelete((__bridge CFDictionaryRef)item(name));
        return s == errSecItemNotFound ? errSecSuccess : s;
    }
}

// ---- Trash ----

/// 1 when the folder went to the Trash; 0 with the reason.
WX int wx_trash(const char *path, char **error) {
    @autoreleasepool {
        NSError *e = nil;
        if ([NSFileManager.defaultManager trashItemAtURL:[NSURL fileURLWithPath:@(path)] resultingItemURL:nil error:&e]) return 1;
        setError(error, e.localizedDescription);
        return 0;
    }
}

// ---- hot key ----

typedef void (*wx_pressed)(void);
static wx_pressed hotKeyPressed;
static EventHotKeyRef hotKey;

static OSStatus onHotKey(EventHandlerCallRef next, EventRef event, void *user) {
    if (hotKeyPressed) hotKeyPressed();
    return noErr;
}

/// Control+Option+S, from any app, until wx_hotkey_off. On the main thread. 0: it is taken.
WX int wx_hotkey_on(wx_pressed pressed) {
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        EventTypeSpec type = { kEventClassKeyboard, kEventHotKeyPressed };
        InstallApplicationEventHandler(onHotKey, 1, &type, NULL, NULL);
    });
    hotKeyPressed = pressed;
    if (hotKey) return 1;
    EventHotKeyID id = { 'wtnx', 1 };
    return RegisterEventHotKey(kVK_ANSI_S, controlKey | optionKey, id, GetApplicationEventTarget(), 0, &hotKey) == noErr;
}

WX void wx_hotkey_off(void) {
    if (hotKey) UnregisterEventHotKey(hotKey);
    hotKey = NULL;
}

// ---- windows ----

/// An empty unified toolbar makes the title bar as tall as the app's own top bar (52), so macOS
/// centers its three buttons in it and keeps them there when the window is resized. In full
/// screen it would be an empty strip over the app: it is taken out meanwhile.
WX void wx_unified_title_bar(void *handle) {
    id object = (__bridge id)handle;
    NSWindow *window = [object isKindOfClass:NSView.class] ? [object window] : [object isKindOfClass:NSWindow.class] ? object : nil;
    if (!window || window.toolbar) return;
    __weak NSWindow *weak = window;
    void (^show)(void) = ^{
        NSWindow *w = weak;
        w.toolbar = [[NSToolbar alloc] initWithIdentifier:@"witnix"];
        w.toolbar.allowsUserCustomization = NO;
        w.toolbarStyle = NSWindowToolbarStyleUnified;
        w.titlebarSeparatorStyle = NSTitlebarSeparatorStyleNone;
    };
    show();
    NSNotificationCenter *center = NSNotificationCenter.defaultCenter;
    [center addObserverForName:NSWindowWillEnterFullScreenNotification object:window queue:nil usingBlock:^(NSNotification *n) { weak.toolbar = nil; }];
    [center addObserverForName:NSWindowDidExitFullScreenNotification object:window queue:nil usingBlock:^(NSNotification *n) { show(); }];
}

/// System Settings > Accessibility > Display > "Reduce motion".
WX int wx_reduce_motion(void) {
    return NSWorkspace.sharedWorkspace.accessibilityDisplayShouldReduceMotion ? 1 : 0;
}

/// The system's "About" panel, from Info.plist.
WX void wx_about(void) {
    [NSApp activateIgnoringOtherApps:YES];
    [NSApp orderFrontStandardAboutPanel:nil];
}
