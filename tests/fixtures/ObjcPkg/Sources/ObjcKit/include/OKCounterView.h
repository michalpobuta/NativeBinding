#import <UIKit/UIKit.h>

NS_ASSUME_NONNULL_BEGIN

/// a UIKit subclass used as a real view
@interface OKCounterView : UIView
@property (nonatomic) NSInteger count;
@property (nonatomic, readonly) UILabel *label;
- (void)increment;
@end

NS_ASSUME_NONNULL_END
