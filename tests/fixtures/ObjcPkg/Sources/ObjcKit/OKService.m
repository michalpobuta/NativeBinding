#import "OKService.h"

@implementation OKDefaultService
+ (NSString *)serviceName { return @"default-service"; }
+ (NSInteger)twice:(NSInteger)value { return value * 2; }
@end

@implementation OKRegistry
+ (Class<OKService>)service { return [OKDefaultService class]; }
@end
