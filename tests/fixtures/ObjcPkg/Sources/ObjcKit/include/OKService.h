#import <Foundation/Foundation.h>

NS_ASSUME_NONNULL_BEGIN

/// static requirements, reached through a metatype (`Class<OKService>` is `any OKService.Type` in Swift)
@protocol OKService <NSObject>
+ (NSString *)serviceName;
+ (NSInteger)twice:(NSInteger)value;
@end

@interface OKDefaultService : NSObject <OKService>
@end

@interface OKRegistry : NSObject
+ (Class<OKService>)service;
@end

NS_ASSUME_NONNULL_END
