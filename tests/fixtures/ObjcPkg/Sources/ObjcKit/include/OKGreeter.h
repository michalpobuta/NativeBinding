#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import "OKTypes.h"

NS_ASSUME_NONNULL_BEGIN

@class OKGreeter;

/// implemented in C#
@protocol OKGreeterDelegate <NSObject>
- (NSString *)greeter:(OKGreeter *)greeter nameForIndex:(NSInteger)index;
@optional
- (void)greeterDidFinish:(OKGreeter *)greeter;
@end

@interface OKGreeter : NSObject
@property (nonatomic, weak, nullable) id<OKGreeterDelegate> delegate;
@property (nonatomic, copy) NSString *prefix;
@property (nonatomic) OKColor color;
@property (nonatomic) OKFlags flags;
@property (nonatomic, readonly) NSInteger finishCount;
- (instancetype)initWithPrefix:(NSString *)prefix;
/// asks the delegate for a name: "<prefix> <name>"
- (NSString *)greetIndex:(NSInteger)index;
/// nil for an unknown key
- (nullable NSString *)lookup:(NSString *)key;
/// "bad" fails with OKErrorDomain code 7
- (nullable NSString *)loadName:(NSString *)name error:(NSError **)error;
/// block passed in: called synchronously, its result handed to completion
- (void)transform:(NSString *)input with:(OKTransform)block completion:(void (^)(NSString *result))completion;
/// block handed out
- (OKTransform)makeUppercaser;
/// completion handler; Swift also imports it as `fetchValue() async throws -> String`
- (void)fetchValueWithCompletion:(void (^)(NSString * _Nullable value, NSError * _Nullable error))completion;
- (NSString *)describeColor:(OKColor)color flags:(OKFlags)flags;
- (double)lengthOf:(OKPoint)point;
/// dictionaries keyed by typed string enums (a library one and a UIKit one)
- (NSString *)describeParams:(NSDictionary<OKParam, id> *)params;
- (NSDictionary<OKParam, OKStatus> *)echoStatuses:(NSDictionary<OKParam, OKStatus> *)statuses;
- (NSString *)openURL:(NSURL *)url options:(NSDictionary<UIApplicationOpenURLOptionsKey, id> *)options;
/// a block that returns an array: no rule in bgen's block trampolines (skipped with a reason)
- (NSInteger)countWords:(NSArray<NSString *> * (^)(NSString *sentence))splitter;
@end

/// category
@interface OKGreeter (Extras)
- (NSString *)shout:(NSString *)text;
@end

NS_ASSUME_NONNULL_END
