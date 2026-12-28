// Native iOS AVAudioSession helper for vbams push-to-talk voice Q&A.
// Configures PlayAndRecord with DefaultToSpeaker + AllowBluetooth and tracks audio interruptions
// (phone calls, Siri, route changes) so Unity can pause/resume voice safely.

#import <AVFoundation/AVFoundation.h>
#import <Foundation/Foundation.h>

static bool s_Interrupted = false;
static id s_InterruptionObserver = nil;

extern "C" bool Vbams_ConfigureAudioSession()
{
    AVAudioSession *session = [AVAudioSession sharedInstance];
    NSError *error = nil;

    AVAudioSessionCategoryOptions options =
        AVAudioSessionCategoryOptionDefaultToSpeaker |
        AVAudioSessionCategoryOptionAllowBluetooth |
        AVAudioSessionCategoryOptionAllowBluetoothA2DP;

    if (![session setCategory:AVAudioSessionCategoryPlayAndRecord
                         mode:AVAudioSessionModeVoiceChat
                      options:options
                        error:&error])
    {
        NSLog(@"[Labels] AVAudioSession setCategory failed: %@", error.localizedDescription);
        return false;
    }

    if (![session setActive:YES error:&error])
    {
        NSLog(@"[Labels] AVAudioSession setActive failed: %@", error.localizedDescription);
        return false;
    }

    if (s_InterruptionObserver == nil)
    {
        s_InterruptionObserver = [[NSNotificationCenter defaultCenter]
            addObserverForName:AVAudioSessionInterruptionNotification
                        object:session
                         queue:nil
                    usingBlock:^(NSNotification *notification) {
                        NSNumber *typeValue = notification.userInfo[AVAudioSessionInterruptionTypeKey];
                        if (typeValue == nil)
                            return;
                        AVAudioSessionInterruptionType type =
                            (AVAudioSessionInterruptionType)typeValue.unsignedIntegerValue;
                        if (type == AVAudioSessionInterruptionTypeBegan)
                        {
                            s_Interrupted = true;
                            NSLog(@"[Labels] AVAudioSession interruption began");
                        }
                        else if (type == AVAudioSessionInterruptionTypeEnded)
                        {
                            s_Interrupted = false;
                            NSError *resumeError = nil;
                            [[AVAudioSession sharedInstance] setActive:YES error:&resumeError];
                            NSLog(@"[Labels] AVAudioSession interruption ended");
                        }
                    }];
    }

    return true;
}

extern "C" void Vbams_DeactivateAudioSession()
{
    NSError *error = nil;
    [[AVAudioSession sharedInstance] setActive:NO
                                   withOptions:AVAudioSessionSetActiveOptionNotifyOthersOnDeactivation
                                         error:&error];
}

extern "C" bool Vbams_IsAudioInterrupted()
{
    return s_Interrupted;
}
