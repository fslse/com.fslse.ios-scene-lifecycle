#pragma once

#import <UIKit/UIKit.h>

@class UnityAppController;

@interface UnityScene : UIResponder <UIWindowSceneDelegate>
@end

void UnityPrepareLaunchURL(UnityAppController* controller, NSURL* url);
void UnityDeliverPendingSceneLinks(UnityAppController* controller);
void UnitySetAbsoluteURLFromCallback(NSURL* url);
