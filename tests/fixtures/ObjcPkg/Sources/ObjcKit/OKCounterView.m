#import "OKCounterView.h"

@implementation OKCounterView

- (instancetype)initWithFrame:(CGRect)frame {
    if ((self = [super initWithFrame:frame])) {
        _label = [[UILabel alloc] initWithFrame:self.bounds];
        _label.text = @"0";
        [self addSubview:_label];
    }
    return self;
}

- (void)setCount:(NSInteger)count { _count = count; self.label.text = [NSString stringWithFormat:@"%ld", (long)count]; }
- (void)increment { self.count = self.count + 1; }

@end
