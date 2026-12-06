#import <UIKit/UIKit.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#include <cstdint>

extern "C" UIViewController *UnityGetGLViewController();
extern "C" void UnitySendMessage(const char *, const char *, const char *);

@interface SakuraFilePicker : NSObject <UIDocumentPickerDelegate>
@property(nonatomic, copy) NSString *receiver;
@property(nonatomic) int64_t maxBytes;
@property(nonatomic, strong) NSURL *stagedFile;
@end

static SakuraFilePicker *activePicker;

@implementation SakuraFilePicker
- (void)documentPickerWasCancelled:(UIDocumentPickerViewController *)controller
{
    UnitySendMessage(self.receiver.UTF8String, "OnImportError", "Model import canceled.");
    activePicker = nil;
}

- (void)documentPicker:(UIDocumentPickerViewController *)controller didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls
{
    NSURL *source = urls.firstObject;
    NSString *extension = source.pathExtension.lowercaseString;
    if (source == nil || ![@[@"vrm", @"pmx", @"zip"] containsObject:extension]) {
        UnitySendMessage(self.receiver.UTF8String, "OnImportError",
                         "Choose a VRM or PMX file, or a ZIP containing the model and its textures.");
        activePicker = nil;
        return;
    }

    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), ^{
        NSFileManager *files = [NSFileManager new];
        NSURL *directory = [[NSURL fileURLWithPath:NSTemporaryDirectory() isDirectory:YES]
            URLByAppendingPathComponent:[@"sakura-import-" stringByAppendingString:NSUUID.UUID.UUIDString] isDirectory:YES];
        NSURL *staged = [directory URLByAppendingPathComponent:source.lastPathComponent isDirectory:NO];
        BOOL scoped = [source startAccessingSecurityScopedResource];
        NSError *coordinationError = nil;
        __block NSString *failure = @"The iPhone could not read the model file. Download it in Files and try again.";
        NSFileCoordinator *coordinator = [[NSFileCoordinator alloc] initWithFilePresenter:nil];
        [coordinator coordinateReadingItemAtURL:source options:0 error:&coordinationError byAccessor:^(NSURL *readable) {
            NSDictionary *values = [readable resourceValuesForKeys:@[NSURLFileSizeKey, NSURLIsRegularFileKey] error:nullptr];
            NSNumber *size = values[NSURLFileSizeKey];
            if (![values[NSURLIsRegularFileKey] boolValue] || size == nil) return;
            if (size.longLongValue > self.maxBytes) {
                failure = @"Model package exceeds 512 MB.";
                return;
            }
            if ([files createDirectoryAtURL:directory withIntermediateDirectories:NO attributes:nil error:nullptr] &&
                [files copyItemAtURL:readable toURL:staged error:nullptr]) failure = nil;
        }];
        if (scoped) [source stopAccessingSecurityScopedResource];
        if (failure != nil || coordinationError != nil) {
            [files removeItemAtURL:directory error:nullptr];
            dispatch_async(dispatch_get_main_queue(), ^{
                activePicker = nil;
                UnitySendMessage(self.receiver.UTF8String, "OnImportError",
                                 (failure ?: @"The iPhone could not finish reading the model file.").UTF8String);
            });
            return;
        }
        dispatch_async(dispatch_get_main_queue(), ^{
            self.stagedFile = staged;
            UnitySendMessage(self.receiver.UTF8String, "OnModelSelected", staged.path.UTF8String);
        });
    });
}
@end

extern "C" void SakuraIosChooseModel(const char *receiver, int64_t maxBytes)
{
    NSString *target = @(receiver);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (activePicker != nil) {
            UnitySendMessage(target.UTF8String, "OnImportError", "Wait for the current model import to finish.");
            return;
        }
        UIViewController *presenter = UnityGetGLViewController();
        if (presenter.view.window == nil || presenter.presentedViewController != nil) {
            UnitySendMessage(target.UTF8String, "OnImportError", "Files could not open. Try importing the model again.");
            return;
        }
        activePicker = [SakuraFilePicker new];
        activePicker.receiver = target;
        activePicker.maxBytes = maxBytes;
        // VRM and PMX can appear as generic data when their originating app does not declare a type.
        UIDocumentPickerViewController *picker = [[UIDocumentPickerViewController alloc]
            initForOpeningContentTypes:@[UTTypeData] asCopy:NO];
        picker.modalPresentationStyle = UIModalPresentationFullScreen;
        picker.delegate = activePicker;
        [presenter presentViewController:picker animated:YES completion:nil];
    });
}

extern "C" void SakuraIosFinishImport(const char *path)
{
    NSString *completed = @(path);
    dispatch_async(dispatch_get_main_queue(), ^{
        NSURL *staged = activePicker.stagedFile;
        if (![staged.path isEqualToString:completed]) return;
        [NSFileManager.defaultManager removeItemAtURL:staged.URLByDeletingLastPathComponent error:nullptr];
        activePicker = nil;
    });
}
