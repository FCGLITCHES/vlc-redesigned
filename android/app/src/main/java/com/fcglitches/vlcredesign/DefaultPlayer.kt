package com.fcglitches.vlcredesign

import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.AssetFileDescriptor
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.provider.OpenableColumns
import android.provider.Settings as AndroidSettings

/** What opens videos, or music, when a file is tapped in another app. */
sealed interface Opener {
    data object Us : Opener
    /** No default yet: Android asks each time. */
    data object Asks : Opener
    data class Other(val name: String, val app: String) : Opener
}

/**
 * Android has no call to become the default player. It asks which app to use when a file is opened and none is set, with
 * "Always" as an answer, so a short clip of our own is opened that way; [WelcomeClips] serves it.
 */
object DefaultPlayer {
    private fun clip(context: Context, video: Boolean): Uri = Uri.parse("content://${context.packageName}.welcome/${if (video) "video.mp4" else "song.m4a"}")

    private fun intent(context: Context, video: Boolean) = Intent(Intent.ACTION_VIEW)
        .setDataAndType(clip(context, video), if (video) "video/*" else "audio/*").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)

    fun now(context: Context, video: Boolean): Opener {
        val packages = context.packageManager
        val ask = intent(context, video)
        val found = packages.resolveActivity(ask, PackageManager.MATCH_DEFAULT_ONLY)?.activityInfo ?: return Opener.Asks
        return when {
            found.packageName == context.packageName -> Opener.Us
            // With no default the answer is Android's own question, which isn't one of the apps that can open it.
            packages.queryIntentActivities(ask, PackageManager.MATCH_DEFAULT_ONLY).none { it.activityInfo.packageName == found.packageName && it.activityInfo.name == found.name } -> Opener.Asks
            else -> Opener.Other(found.applicationInfo.loadLabel(packages).toString(), found.packageName)
        }
    }

    /** Lets Android ask, or opens the page of the app that is the default now, which is the only place to clear that. */
    fun choose(context: Context, video: Boolean) {
        val now = now(context, video)
        runCatching {
            context.startActivity(
                if (now is Opener.Other) Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", now.app, null)) else intent(context, video)
            )
        }
    }

    /** Whether this came back from [choose]: true for the video, false for the song, null for anything else. */
    fun answer(context: Context, uri: Uri): Boolean? =
        if (uri.authority == "${context.packageName}.welcome") uri == clip(context, true) else null
}

/** The two short clips [DefaultPlayer] has opened; another app that is picked for once plays them. */
class WelcomeClips : ContentProvider() {
    private fun isVideo(uri: Uri) = uri.lastPathSegment == "video.mp4"

    override fun onCreate() = true
    override fun getType(uri: Uri) = if (isVideo(uri)) "video/mp4" else "audio/mp4"
    override fun openAssetFile(uri: Uri, mode: String): AssetFileDescriptor? =
        context?.resources?.openRawResourceFd(if (isVideo(uri)) R.raw.welcome_video else R.raw.welcome_song)

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, args: Array<out String>?, order: String?): Cursor {
        val columns = (projection ?: arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE)).filter { it == OpenableColumns.DISPLAY_NAME || it == OpenableColumns.SIZE }
        return MatrixCursor(columns.toTypedArray()).apply {
            addRow(columns.map { if (it == OpenableColumns.SIZE) openAssetFile(uri, "r")?.use { clip -> clip.length } else if (isVideo(uri)) "Welcome.mp4" else "Welcome.m4a" })
        }
    }

    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun update(uri: Uri, values: ContentValues?, selection: String?, args: Array<out String>?) = 0
    override fun delete(uri: Uri, selection: String?, args: Array<out String>?) = 0
}
