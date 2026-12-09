#import "UnityScene.h"
#import "UnityAppController.h"
#include "Unity/UnityInterface.h"

extern bool _unityAppReady;

@interface UnityAppController (SceneStartup)
- (void)initUnityApplicationNoGraphics;
@end

typedef void (^SceneLink)(UnityAppController*);
static NSMutableArray<SceneLink>* s_PendingLinks;
static NSURL* s_LaunchURL;
static NSURL* s_URLToSkip;

void UnityPrepareLaunchURL(UnityAppController* controller, NSURL* url)
{
    if (s_LaunchURL != nil || url == nil)
        return;

    [controller initUnityApplicationNoGraphics];
    s_LaunchURL = url;
    UnitySetAbsoluteURL(url.absoluteString.UTF8String);
}

void UnityDeliverPendingSceneLinks(UnityAppController* controller)
{
    NSArray<SceneLink>* links = s_PendingLinks;
    s_PendingLinks = nil;
    for (SceneLink deliver in links)
        deliver(controller);
    s_LaunchURL = nil;
}

void UnitySetAbsoluteURLFromCallback(NSURL* url)
{
    // The launch URL was set before Awake. Let the delegate still notify native plugins.
    if ([s_URLToSkip isEqual: url])
    {
        s_URLToSkip = nil;
        return;
    }
    UnitySetAbsoluteURL(url.absoluteString.UTF8String);
}

static void ForwardLink(NSURL* url, NSDictionary* options, NSUserActivity* activity)
{
    if (url.absoluteString.length == 0)
        return;

    BOOL pending = !_unityAppReady;
    SceneLink deliver = ^(UnityAppController* controller) {
        NSURL* previous = s_URLToSkip;
        s_URLToSkip = nil;
        if (pending && [s_LaunchURL isEqual: url])
        {
            s_URLToSkip = url;
            s_LaunchURL = nil;
        }

        UIApplication* app = UIApplication.sharedApplication;
        if (activity != nil)
            [controller application: app continueUserActivity: activity
                restorationHandler: ^(NSArray<id<UIUserActivityRestoring>>* objects) {}];
        else
            [controller application: app openURL: url options: options];
        s_URLToSkip = previous;
    };

    if (!pending)
    {
        deliver(GetAppController());
        return;
    }
    UnityPrepareLaunchURL(GetAppController(), url);
    if (s_PendingLinks == nil)
        s_PendingLinks = [NSMutableArray array];
    [s_PendingLinks addObject: [deliver copy]];
}

static void OpenURLContext(UIOpenURLContext* context)
{
    NSMutableDictionary<NSString*, id>* options = [NSMutableDictionary dictionary];
    options[UIApplicationOpenURLOptionsSourceApplicationKey] = context.options.sourceApplication;
    options[UIApplicationOpenURLOptionsAnnotationKey] = context.options.annotation;
    options[UIApplicationOpenURLOptionsOpenInPlaceKey] = @(context.options.openInPlace);
#if defined(__IPHONE_14_5)
    if (@available(iOS 14.5, *))
        options[UIApplicationOpenURLOptionsEventAttributionKey] = context.options.eventAttribution;
#endif
    ForwardLink(context.URL, options, nil);
}

static void OpenUniversalLink(NSUserActivity* activity)
{
    if ([activity.activityType isEqualToString: NSUserActivityTypeBrowsingWeb])
        ForwardLink(activity.webpageURL, nil, activity);
}

static BOOL IsApplicationScene(UIScene* scene)
{
    return [scene isKindOfClass: UIWindowScene.class]
        && [scene.session.role isEqualToString: UIWindowSceneSessionRoleApplication];
}

@implementation UnityScene

- (void)scene:(UIScene*)scene willConnectToSession:(UISceneSession*)session options:(UISceneConnectionOptions*)options
{
    if (!IsApplicationScene(scene))
        return;
    for (UIOpenURLContext* context in options.URLContexts)
        OpenURLContext(context);
    for (NSUserActivity* activity in options.userActivities)
        OpenUniversalLink(activity);
}

- (void)sceneWillEnterForeground:(UIScene*)scene
{
    if (!IsApplicationScene(scene))
        return;
    UnityAppController* controller = GetAppController();
    [controller initUnityWithScene: (UIWindowScene*)scene];
    [controller applicationWillEnterForeground: UIApplication.sharedApplication];
}

- (void)sceneDidBecomeActive:(UIScene*)scene
{
    if (IsApplicationScene(scene))
        [GetAppController() applicationDidBecomeActive: UIApplication.sharedApplication];
}

- (void)sceneWillResignActive:(UIScene*)scene
{
    if (IsApplicationScene(scene))
        [GetAppController() applicationWillResignActive: UIApplication.sharedApplication];
}

- (void)sceneDidEnterBackground:(UIScene*)scene
{
    if (IsApplicationScene(scene))
        [GetAppController() applicationDidEnterBackground: UIApplication.sharedApplication];
}

- (void)scene:(UIScene*)scene openURLContexts:(NSSet<UIOpenURLContext*>*)contexts
{
    if (IsApplicationScene(scene))
        for (UIOpenURLContext* context in contexts)
            OpenURLContext(context);
}

- (void)scene:(UIScene*)scene continueUserActivity:(NSUserActivity*)activity
{
    if (IsApplicationScene(scene))
        OpenUniversalLink(activity);
}

@end
