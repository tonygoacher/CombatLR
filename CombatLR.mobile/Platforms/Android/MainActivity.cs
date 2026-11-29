using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Microsoft.Maui.ApplicationModel;
using AndroidX.Browser.Trusted;

namespace CombatLR.mobile
{
    [Activity(
        Theme = "@style/Maui.SplashTheme",
        MainLauncher = true,
        LaunchMode = LaunchMode.SingleTop,
        ScreenOrientation = Android.Content.PM.ScreenOrientation.Landscape,
        ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        private const int PickCombatLRFolderRequest = 4212;
        private static TaskCompletionSource<Android.Net.Uri?>? _folderPickerCompletion;

        public static Task<Android.Net.Uri?> PickCombatLRFolderAsync()
        {
            if (Platform.CurrentActivity is not MainActivity activity)
                throw new InvalidOperationException("The Android activity is not available.");

            if (_folderPickerCompletion is not null)
                throw new InvalidOperationException("A folder selection is already in progress.");

            _folderPickerCompletion = new TaskCompletionSource<Android.Net.Uri?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission |
                            ActivityFlags.GrantWriteUriPermission |
                            ActivityFlags.GrantPersistableUriPermission |
                            ActivityFlags.GrantPrefixUriPermission);

            activity.StartActivityForResult(intent, PickCombatLRFolderRequest);
            return _folderPickerCompletion.Task;
        }

        protected override void OnActivityResult(
            int requestCode,
            Result resultCode,
            Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);

            if (requestCode != PickCombatLRFolderRequest)
                return;

            var completion = _folderPickerCompletion;
            _folderPickerCompletion = null;

            if (completion is null)
                return;

            var uri = data?.Data;
            if (resultCode == Result.Ok && uri is not null)
            {
                try
                {
                    ContentResolver?.TakePersistableUriPermission(
                        uri,
                        ActivityFlags.GrantReadUriPermission |
                        ActivityFlags.GrantWriteUriPermission);
                    completion.TrySetResult(uri);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            }
            else
            {
                completion.TrySetResult(null);
            }
        }
    }
}
