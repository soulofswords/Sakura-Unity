#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include <cstdlib>
#include <cstring>

static NSDictionary *PreferenceQuery()
{
    return @{
        (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
        (__bridge id)kSecAttrService: @"app.sakura.mobile",
        (__bridge id)kSecAttrAccount: @"mobile-preferences"
    };
}

extern "C" int SakuraIosReadPreferences(char **json)
{
    *json = nullptr;
    NSMutableDictionary *query = [PreferenceQuery() mutableCopy];
    query[(__bridge id)kSecReturnData] = @YES;
    query[(__bridge id)kSecMatchLimit] = (__bridge id)kSecMatchLimitOne;
    CFTypeRef result = nullptr;
    OSStatus status = SecItemCopyMatching((__bridge CFDictionaryRef)query, &result);
    if (status == errSecItemNotFound) return 0;
    if (status != errSecSuccess) return status;
    NSData *data = CFBridgingRelease(result);
    NSString *text = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
    if (text == nil) return errSecDecode;
    *json = strdup(text.UTF8String);
    return *json == nullptr ? errSecAllocate : 0;
}

extern "C" void SakuraIosReleasePreferences(char *json)
{
    std::free(json);
}

extern "C" int SakuraIosSavePreferences(const char *json)
{
    if (json == nullptr) return errSecParam;
    NSData *data = [NSData dataWithBytes:json length:std::strlen(json)];
    NSDictionary *query = PreferenceQuery();
    NSDictionary *attributes = @{ (__bridge id)kSecValueData: data };
    OSStatus status = SecItemUpdate((__bridge CFDictionaryRef)query, (__bridge CFDictionaryRef)attributes);
    if (status != errSecItemNotFound) return status;
    NSMutableDictionary *item = [query mutableCopy];
    item[(__bridge id)kSecValueData] = data;
    item[(__bridge id)kSecAttrAccessible] = (__bridge id)kSecAttrAccessibleWhenUnlockedThisDeviceOnly;
    return SecItemAdd((__bridge CFDictionaryRef)item, nullptr);
}
