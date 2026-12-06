#import <AVFoundation/AVFoundation.h>
#import <AVFAudio/AVAudioApplication.h>
#import <Speech/Speech.h>
#import <UIKit/UIKit.h>

extern "C" void UnitySendMessage(const char *, const char *, const char *);

static NSString *LocaleForLanguage(NSString *language)
{
    if ([language isEqualToString:@"Hindi"]) return @"hi-IN";
    if ([language isEqualToString:@"Japanese"]) return @"ja-JP";
    return @"en-IN";
}

static void SendSpeechEvent(NSString *receiver, const char *method, int revision, NSString *text)
{
    UnitySendMessage(receiver.UTF8String, method, [NSString stringWithFormat:@"%d:%@", revision, text].UTF8String);
}

@interface SakuraSpeechInput : NSObject
@property(nonatomic, copy) NSString *receiver;
@property(nonatomic) int revision;
@property(nonatomic, strong) SFSpeechRecognizer *recognizer;
@property(nonatomic, strong) SFSpeechAudioBufferRecognitionRequest *request;
@property(nonatomic, strong) SFSpeechRecognitionTask *task;
@property(nonatomic, strong) AVAudioEngine *engine;
@property(nonatomic, copy) NSString *audioCategory;
@property(nonatomic, copy) NSString *audioMode;
@property(nonatomic) AVAudioSessionCategoryOptions audioOptions;
@property(nonatomic, copy) NSString *transcript;
@property(nonatomic) BOOL finishing;
- (void)start:(NSString *)language;
- (void)finish;
- (void)completeWithError:(NSString *)error;
- (void)stopRecording;
- (void)stop;
- (void)deactivated:(NSNotification *)note;
- (void)backgrounded:(NSNotification *)note;
@end

static SakuraSpeechInput *activeInput;

@implementation SakuraSpeechInput
- (void)start:(NSString *)language
{
    self.recognizer = [[SFSpeechRecognizer alloc] initWithLocale:[NSLocale localeWithLocaleIdentifier:LocaleForLanguage(language)]];
    if (!self.recognizer.available) {
        [self completeWithError:@"Apple speech recognition is unavailable for this language right now."];
        return;
    }

    AVAudioSession *audio = AVAudioSession.sharedInstance;
    self.audioCategory = audio.category;
    self.audioMode = audio.mode;
    self.audioOptions = audio.categoryOptions;
    if (![audio setCategory:AVAudioSessionCategoryPlayAndRecord mode:AVAudioSessionModeMeasurement
                      options:AVAudioSessionCategoryOptionDefaultToSpeaker error:nullptr] ||
        ![audio setActive:YES error:nullptr]) {
        [self completeWithError:@"Sakura could not start microphone recording. Try again."];
        return;
    }

    AVAudioEngine *engine = [AVAudioEngine new];
    AVAudioInputNode *input = engine.inputNode;
    AVAudioFormat *format = [input outputFormatForBus:0];
    if (input == nil || format.channelCount == 0 || format.sampleRate == 0) {
        [self completeWithError:@"The iPhone microphone is unavailable."];
        return;
    }

    SFSpeechAudioBufferRecognitionRequest *request = [SFSpeechAudioBufferRecognitionRequest new];
    request.shouldReportPartialResults = YES;
    request.requiresOnDeviceRecognition = self.recognizer.supportsOnDeviceRecognition;
    self.request = request;
    __weak SakuraSpeechInput *weakInput = self;
    self.task = [self.recognizer recognitionTaskWithRequest:request resultHandler:^(SFSpeechRecognitionResult *result, NSError *error) {
        dispatch_async(dispatch_get_main_queue(), ^{
            SakuraSpeechInput *recording = weakInput;
            if (recording == nil || recording != activeInput) return;
            if (result.bestTranscription.formattedString.length > 0)
                recording.transcript = result.bestTranscription.formattedString;
            if (result.isFinal) [recording completeWithError:nil];
            else if (error != nil) [recording completeWithError:
                recording.finishing && recording.transcript.length > 0 ? nil : @"Speech recognition stopped. Please try again."];
        });
    }];

    [input installTapOnBus:0 bufferSize:1024 format:format block:^(AVAudioPCMBuffer *buffer, AVAudioTime *when) {
        [request appendAudioPCMBuffer:buffer];
    }];
    self.engine = engine;
    [engine prepare];
    if (![engine startAndReturnError:nullptr]) {
        [self completeWithError:@"Sakura could not start microphone recording. Try again."];
        return;
    }

    NSNotificationCenter *notifications = NSNotificationCenter.defaultCenter;
    [notifications addObserver:self selector:@selector(interrupted:) name:AVAudioSessionInterruptionNotification object:audio];
    [notifications addObserver:self selector:@selector(deactivated:) name:UIApplicationWillResignActiveNotification object:nil];
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 30 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        SakuraSpeechInput *recording = weakInput;
        if (recording != nil && recording == activeInput) [recording finish];
    });
}

- (void)interrupted:(NSNotification *)note
{
    if ([note.userInfo[AVAudioSessionInterruptionTypeKey] unsignedIntegerValue] != AVAudioSessionInterruptionTypeBegan) return;
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self == activeInput) [self completeWithError:@"Microphone recording was interrupted. Tap to try again."];
    });
}

- (void)backgrounded:(NSNotification *)note
{
    if (self == activeInput) [self completeWithError:@"Microphone off"];
}

- (void)deactivated:(NSNotification *)note
{
    [self backgrounded:note];
}

- (void)finish
{
    if (self.finishing) return;
    if (self.engine == nil) {
        [self completeWithError:@"Microphone off"];
        return;
    }
    self.finishing = YES;
    [self stopRecording];
    __weak SakuraSpeechInput *weakInput = self;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 3 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{
        SakuraSpeechInput *recording = weakInput;
        if (recording != nil && recording == activeInput) [recording completeWithError:nil];
    });
}

- (void)completeWithError:(NSString *)error
{
    if (error == nil && self.transcript.length == 0) error = @"No speech was recognized. Try again.";
    SendSpeechEvent(self.receiver, error == nil ? "OnTranscript" : "OnRecognitionError", self.revision, error ?: self.transcript);
    [self stop];
}

- (void)stopRecording
{
    if (self.engine != nil) {
        [self.engine stop];
        [self.engine.inputNode removeTapOnBus:0];
        self.engine = nil;
        [self.request endAudio];
    }
    if (self.audioCategory != nil) {
        [AVAudioSession.sharedInstance setCategory:self.audioCategory mode:self.audioMode options:self.audioOptions error:nullptr];
        self.audioCategory = nil;
    }
}

- (void)stop
{
    [NSNotificationCenter.defaultCenter removeObserver:self];
    [self stopRecording];
    [self.task cancel];
    activeInput = nil;
}
@end

extern "C" void SakuraIosListen(const char *language, const char *receiver, int revision)
{
    NSString *chosenLanguage = @(language);
    NSString *target = @(receiver);
    dispatch_async(dispatch_get_main_queue(), ^{
        [activeInput stop];
        NSBundle *bundle = NSBundle.mainBundle;
        if ([bundle objectForInfoDictionaryKey:@"NSSpeechRecognitionUsageDescription"] == nil ||
            [bundle objectForInfoDictionaryKey:@"NSMicrophoneUsageDescription"] == nil) {
            SendSpeechEvent(target, "OnRecognitionError", revision, @"This iPhone build is missing speech and microphone permissions.");
            return;
        }
        SakuraSpeechInput *recording = [SakuraSpeechInput new];
        recording.receiver = target;
        recording.revision = revision;
        activeInput = recording;
        [NSNotificationCenter.defaultCenter addObserver:recording selector:@selector(backgrounded:)
                                                   name:UIApplicationDidEnterBackgroundNotification object:nil];
        [SFSpeechRecognizer requestAuthorization:^(SFSpeechRecognizerAuthorizationStatus status) {
            dispatch_async(dispatch_get_main_queue(), ^{
                if (recording != activeInput) return;
                if (status != SFSpeechRecognizerAuthorizationStatusAuthorized) {
                    [recording completeWithError:@"Allow Speech Recognition for Sakura Mobile in iPhone Settings."];
                    return;
                }
                void (^permission)(BOOL) = ^(BOOL granted) {
                    dispatch_async(dispatch_get_main_queue(), ^{
                        if (recording != activeInput) return;
                        if (granted) [recording start:chosenLanguage];
                        else [recording completeWithError:@"Allow microphone access for Sakura Mobile in iPhone Settings."];
                    });
                };
                if (@available(iOS 17.0, *)) [AVAudioApplication requestRecordPermissionWithCompletionHandler:permission];
                else [AVAudioSession.sharedInstance requestRecordPermission:permission];
            });
        }];
    });
}

extern "C" void SakuraIosFinishListening(const char *receiver, int revision)
{
    NSString *target = @(receiver);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (activeInput == nil) SendSpeechEvent(target, "OnRecognitionError", revision, @"Microphone off");
        else if (activeInput.revision == revision) [activeInput finish];
    });
}

extern "C" void SakuraIosCancelListening()
{
    dispatch_async(dispatch_get_main_queue(), ^{ [activeInput stop]; });
}

@interface SakuraSpeechOutput : NSObject <AVSpeechSynthesizerDelegate>
@property(nonatomic, strong) AVSpeechSynthesizer *synthesizer;
@property(nonatomic, copy) NSString *receiver;
@property(nonatomic) int revision;
@end

static SakuraSpeechOutput *activeOutput;

@implementation SakuraSpeechOutput
- (void)speechSynthesizer:(AVSpeechSynthesizer *)synthesizer didStartSpeechUtterance:(AVSpeechUtterance *)utterance
{
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self == activeOutput) SendSpeechEvent(self.receiver, "OnIosSpeechState", self.revision, @"speaking");
    });
}

- (void)speechSynthesizer:(AVSpeechSynthesizer *)synthesizer didFinishSpeechUtterance:(AVSpeechUtterance *)utterance
{
    dispatch_async(dispatch_get_main_queue(), ^{
        if (self != activeOutput) return;
        SendSpeechEvent(self.receiver, "OnIosSpeechState", self.revision, @"done");
        activeOutput = nil;
    });
}

- (void)speechSynthesizer:(AVSpeechSynthesizer *)synthesizer didCancelSpeechUtterance:(AVSpeechUtterance *)utterance
{
    [self speechSynthesizer:synthesizer didFinishSpeechUtterance:utterance];
}
@end

static void StopSpeaking()
{
    SakuraSpeechOutput *output = activeOutput;
    activeOutput = nil;
    output.synthesizer.delegate = nil;
    [output.synthesizer stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
}

extern "C" void SakuraIosSpeak(const char *text, const char *language, const char *receiver, int revision)
{
    NSString *spoken = @(text);
    NSString *chosenLanguage = @(language);
    NSString *target = @(receiver);
    dispatch_async(dispatch_get_main_queue(), ^{
        StopSpeaking();
        AVSpeechSynthesisVoice *voice = [AVSpeechSynthesisVoice voiceWithLanguage:LocaleForLanguage(chosenLanguage)];
        if (voice == nil && [chosenLanguage isEqualToString:@"English"])
            voice = [AVSpeechSynthesisVoice voiceWithLanguage:@"en-US"];
        if (voice == nil) {
            SendSpeechEvent(target, "OnIosSpeechState", revision, @"error");
            return;
        }
        SakuraSpeechOutput *output = [SakuraSpeechOutput new];
        output.receiver = target;
        output.revision = revision;
        output.synthesizer = [AVSpeechSynthesizer new];
        output.synthesizer.delegate = output;
        output.synthesizer.usesApplicationAudioSession = NO;
        AVSpeechUtterance *utterance = [AVSpeechUtterance speechUtteranceWithString:spoken];
        utterance.voice = voice;
        activeOutput = output;
        [output.synthesizer speakUtterance:utterance];
    });
}

extern "C" void SakuraIosStopSpeaking()
{
    dispatch_async(dispatch_get_main_queue(), ^{ StopSpeaking(); });
}
