#import "OKGenerics.h"

@implementation OKBox
- (instancetype)initWithValue:(id)value { if ((self = [super init])) { _value = value; } return self; }
@end

@implementation OKBoxes
+ (OKBox<NSString *> *)stringBox:(NSString *)value { return [[OKBox alloc] initWithValue:value]; }
+ (NSArray<NSString *> *)words:(NSString *)sentence { return [sentence componentsSeparatedByString:@" "]; }
@end
