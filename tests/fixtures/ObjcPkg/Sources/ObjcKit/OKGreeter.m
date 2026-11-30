#import "OKGreeter.h"

@implementation OKGreeter {
    NSInteger _finishCount;
}

- (instancetype)init { return [self initWithPrefix:@"Hello"]; }

- (instancetype)initWithPrefix:(NSString *)prefix {
    if ((self = [super init])) { _prefix = [prefix copy]; _color = OKColorRed; _flags = OKFlagsNone; }
    return self;
}

- (NSInteger)finishCount { return _finishCount; }

- (NSString *)greetIndex:(NSInteger)index {
    NSString *name = [self.delegate greeter:self nameForIndex:index] ?: @"nobody";
    if ([self.delegate respondsToSelector:@selector(greeterDidFinish:)]) { [self.delegate greeterDidFinish:self]; _finishCount++; }
    return [NSString stringWithFormat:@"%@ %@", self.prefix, name];
}

- (NSString *)lookup:(NSString *)key {
    if ([key isEqualToString:@"missing"]) return nil;
    return key.uppercaseString;
}

- (NSString *)loadName:(NSString *)name error:(NSError **)error {
    if ([name isEqualToString:@"bad"]) {
        if (error) *error = [NSError errorWithDomain:OKErrorDomain code:7 userInfo:@{NSLocalizedDescriptionKey: @"bad name"}];
        return nil;
    }
    return [@"loaded:" stringByAppendingString:name];
}

- (void)transform:(NSString *)input with:(OKTransform)block completion:(void (^)(NSString *))completion {
    completion([NSString stringWithFormat:@"[%@]", block(input)]);
}

- (OKTransform)makeUppercaser {
    NSString *prefix = self.prefix;
    return ^NSString *(NSString *input) { return [NSString stringWithFormat:@"%@:%@", prefix, input.uppercaseString]; };
}

- (void)fetchValueWithCompletion:(void (^)(NSString *, NSError *))completion {
    NSString *value = [@"value-of-" stringByAppendingString:self.prefix];
    dispatch_async(dispatch_get_main_queue(), ^{ completion(value, nil); });
}

- (NSString *)describeColor:(OKColor)color flags:(OKFlags)flags {
    return [NSString stringWithFormat:@"color=%ld flags=%lu", (long)color, (unsigned long)flags];
}

- (double)lengthOf:(OKPoint)point { return OKPointLength(point); }

- (NSString *)describeParams:(NSDictionary<OKParam, id> *)params {
    NSMutableArray *parts = [NSMutableArray array];
    for (OKParam k in [params.allKeys sortedArrayUsingSelector:@selector(compare:)]) [parts addObject:[NSString stringWithFormat:@"%@=%@", k, params[k]]];
    return [parts componentsJoinedByString:@","];
}

- (NSDictionary<OKParam, OKStatus> *)echoStatuses:(NSDictionary<OKParam, OKStatus> *)statuses { return statuses; }

- (NSString *)openURL:(NSURL *)url options:(NSDictionary<UIApplicationOpenURLOptionsKey, id> *)options {
    return [NSString stringWithFormat:@"%@ source=%@", url.absoluteString, options[UIApplicationOpenURLOptionsSourceApplicationKey] ?: @"-"];
}

- (NSInteger)countWords:(NSArray<NSString *> * (^)(NSString *))splitter { return (NSInteger)splitter(@"a b c").count; }

@end

@implementation OKGreeter (Extras)
- (NSString *)shout:(NSString *)text { return [text.uppercaseString stringByAppendingString:@"!"]; }
@end
