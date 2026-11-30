#import <Foundation/Foundation.h>

NS_ASSUME_NONNULL_BEGIN

/// lightweight generics
@interface OKBox<__covariant ObjectType> : NSObject
- (instancetype)initWithValue:(ObjectType)value;
@property (nonatomic, readonly) ObjectType value;
@end

@interface OKBoxes : NSObject
+ (OKBox<NSString *> *)stringBox:(NSString *)value;
+ (NSArray<NSString *> *)words:(NSString *)sentence;
@end

NS_ASSUME_NONNULL_END
