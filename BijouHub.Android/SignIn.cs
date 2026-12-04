using Android.App;
using Android.Content;
using Android.Gms.Auth.Api.Identity;
using Android.Gms.Common.Apis;
using Android.Gms.Extensions;

namespace BijouHub.Droid;

// Google sign-in through the phone's own accounts. Google matches the app by its package name and
// signing key, so there's no secret in the app; it hands out a short-lived token each time.
public static class SignIn
{
    public const int RequestCode = 41;
    private const string DriveScope = "https://www.googleapis.com/auth/drive";
    private const string TasksScope = "https://www.googleapis.com/auth/tasks";

    private static AuthorizationRequest Request() =>
        AuthorizationRequest.InvokeBuilder().SetRequestedScopes(new List<Scope> { new(DriveScope), new(TasksScope) })!.Build()!;

    // The token, or null when Google needs to ask the user first. With `ask`, shows that screen, and
    // the answer arrives in the activity's OnActivityResult.
    public static async Task<string?> TokenAsync(Activity activity, bool ask)
    {
        var result = await Identity.GetAuthorizationClient(activity).Authorize(Request()).AsAsync<AuthorizationResult>();
        if (!result!.HasResolution) return result.AccessToken;
        if (ask) activity.StartIntentSenderForResult(result.PendingIntent!.IntentSender, RequestCode, null, 0, 0, 0);
        return null;
    }

    // Without a screen (the widget's sync): only if Google has already said yes.
    public static async Task<string?> TokenAsync(Context context)
    {
        var result = await Identity.GetAuthorizationClient(context).Authorize(Request()).AsAsync<AuthorizationResult>();
        return result!.HasResolution ? null : result.AccessToken;
    }

    public static string? TokenFrom(Activity activity, Intent? data) =>
        Identity.GetAuthorizationClient(activity).GetAuthorizationResultFromIntent(data!)!.AccessToken;
}
