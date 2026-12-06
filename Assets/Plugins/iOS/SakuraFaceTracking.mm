#import <ARKit/ARKit.h>
#include <cmath>
#include <cstring>

// Unity and ARSession's delegate both access this state on the main thread.
@interface SakuraFaceSession : NSObject <ARSessionDelegate> {
@public
    float values[8];
    bool fresh;
    bool failed;
}
@end

@implementation SakuraFaceSession
- (void)session:(ARSession *)session didUpdateAnchors:(NSArray<ARAnchor *> *)anchors
{
    for (ARAnchor *anchor in anchors) {
        if (![anchor isKindOfClass:ARFaceAnchor.class]) continue;
        ARFaceAnchor *face = (ARFaceAnchor *)anchor;
        if (!face.isTracked) { fresh = false; return; }
        const simd_float4x4 rotation = face.transform;
        constexpr float degrees = 57.2957795f;
        values[0] = std::atan2(rotation.columns[1].z, rotation.columns[2].z) * degrees;
        values[1] = std::asin(std::fmax(-1.f, std::fmin(1.f, -rotation.columns[0].z))) * degrees;
        values[2] = std::atan2(rotation.columns[0].y, rotation.columns[0].x) * degrees;
        values[3] = face.blendShapes[ARBlendShapeLocationEyeBlinkLeft].floatValue;
        values[4] = face.blendShapes[ARBlendShapeLocationEyeBlinkRight].floatValue;
        values[5] = face.blendShapes[ARBlendShapeLocationJawOpen].floatValue;
        values[6] = face.blendShapes[ARBlendShapeLocationMouthSmileLeft].floatValue;
        values[7] = face.blendShapes[ARBlendShapeLocationMouthSmileRight].floatValue;
        fresh = true;
        return;
    }
}

- (void)session:(ARSession *)session didRemoveAnchors:(NSArray<ARAnchor *> *)anchors
{
    for (ARAnchor *anchor in anchors)
        if ([anchor isKindOfClass:ARFaceAnchor.class]) fresh = false;
}

- (void)session:(ARSession *)session didFailWithError:(NSError *)error
{
    failed = true;
}

- (void)sessionWasInterrupted:(ARSession *)session
{
    failed = true;
}
@end

static ARSession *session;
static SakuraFaceSession *receiver;

extern "C" int SakuraIosFaceSupported()
{
    return ARFaceTrackingConfiguration.isSupported ? 1 : 0;
}

extern "C" void SakuraIosFaceStop()
{
    session.delegate = nil;
    [session pause];
    session = nil;
    receiver = nil;
}

extern "C" int SakuraIosFaceStart()
{
    if (!SakuraIosFaceSupported()) return 0;
    SakuraIosFaceStop();
    receiver = [SakuraFaceSession new];
    session = [ARSession new];
    session.delegateQueue = dispatch_get_main_queue();
    session.delegate = receiver;
    ARFaceTrackingConfiguration *configuration = [ARFaceTrackingConfiguration new];
    configuration.maximumNumberOfTrackedFaces = 1;
    configuration.lightEstimationEnabled = NO;
    [session runWithConfiguration:configuration];
    return 1;
}

extern "C" int SakuraIosFaceRead(float *sample)
{
    if (receiver == nil || receiver->failed) return -1;
    if (!receiver->fresh) return 0;
    receiver->fresh = false;
    std::memcpy(sample, receiver->values, sizeof(receiver->values));
    return 1;
}
