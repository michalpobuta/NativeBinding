#import <Foundation/Foundation.h>
NS_ASSUME_NONNULL_BEGIN
@interface BKEntry : NSObject
@property (nonatomic, readonly, copy) NSString *name;
+ (instancetype)entryNamed:(NSString *)name;
@end
/// category, implemented in its own object file (BKTag.o)
@interface BKEntry (Tag)
- (NSString *)tag;
@end
FOUNDATION_EXPORT NSString *BKStaticVersion(void);
NS_ASSUME_NONNULL_END
