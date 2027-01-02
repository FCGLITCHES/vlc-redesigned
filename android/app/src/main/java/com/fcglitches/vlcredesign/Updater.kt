package com.fcglitches.vlcredesign

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.net.ConnectivityManager
import android.os.Build
import android.widget.Toast
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.IntentCompat
import androidx.core.content.edit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest

/**
 * Keeps the app up to date from its GitHub releases: looks once a day, downloads in the background on Wi-Fi, checks the
 * file against the published SHA-256 and hands it to Android's installer when the user taps Update. Android itself
 * refuses a file that isn't signed with this app's key.
 */
object Updater {
    enum class State { Unknown, Checking, Newest, Available, Downloading, Ready, Installing, Failed }

    const val AGENT = "VLC-Redesign-Android/${BuildConfig.VERSION_NAME}"
    private const val DAY = 24 * 60 * 60 * 1000L
    private val asset = Regex("""vlc-redesigned-(\d+\.\d+\.\d+)-android\.apk""")

    private class Release(val version: String, val url: String, val size: Long, val sha256: String)

    var state by mutableStateOf(State.Unknown); private set
    /** The newer version, once one is known. */
    var version by mutableStateOf(""); private set
    var progress by mutableFloatStateOf(0f); private set
    var problem by mutableStateOf(""); private set
    val waiting get() = state == State.Available || state == State.Ready || state == State.Installing

    private val scope: CoroutineScope = MainScope()
    private var job: Job? = null
    private var release: Release? = null
    private var file: File? = null

    private fun prefs(context: Context) = context.getSharedPreferences("updates", Context.MODE_PRIVATE)

    /** On every start: looks once a day, or again at once while an update found earlier hasn't been installed. */
    fun daily(context: Context) {
        val app = context.applicationContext
        if (state != State.Unknown || !Settings.get(app).autoUpdate) return
        val p = prefs(app)
        val known = p.getString("found", null)
        val due = System.currentTimeMillis() - p.getLong("checked", 0) !in 0..DAY
        if (due || (known != null && newer(known))) check(app, quiet = true)
    }

    fun check(context: Context, quiet: Boolean = false) {
        if (job?.isActive == true) return
        val app = context.applicationContext
        job = scope.launch {
            state = State.Checking
            try {
                val found = withContext(Dispatchers.IO) { latest() }
                prefs(app).edit { putLong("checked", System.currentTimeMillis()); putString("found", found?.version) }
                if (found == null || !newer(found.version)) {
                    withContext(Dispatchers.IO) { folder(app).deleteRecursively() }
                    state = State.Newest
                    return@launch
                }
                release = found
                version = found.version
                state = State.Available
                val metered = app.getSystemService(ConnectivityManager::class.java).isActiveNetworkMetered
                if (Settings.get(app).autoUpdate && !metered) fetch(app, found)
            } catch (e: IOException) {
                failed(if (quiet) "" else "Couldn't reach GitHub. Check your connection and try again.")
            } catch (e: org.json.JSONException) {
                failed("GitHub's answer made no sense. Try again later.")
            }
        }
    }

    /** What the button does next: look, download, or install. */
    fun go(context: Context) {
        val app = context.applicationContext
        when (state) {
            State.Available -> if (job?.isActive != true) job = scope.launch {
                try { fetch(app, release!!) } catch (e: IOException) { failed("The download stopped. Try again.") }
            }
            State.Ready, State.Installing -> install(app)
            State.Checking, State.Downloading -> Unit
            State.Unknown, State.Newest, State.Failed -> check(app)
        }
    }

    private fun failed(why: String) {
        problem = why
        // A quiet look that finds no connection is no news.
        state = if (why.isEmpty()) State.Unknown else State.Failed
    }

    private fun newer(other: String): Boolean {
        val a = other.split('.').map { it.toIntOrNull() ?: 0 }
        val b = BuildConfig.VERSION_NAME.split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until 3) { val d = a.getOrElse(i) { 0 } - b.getOrElse(i) { 0 }; if (d != 0) return d > 0 }
        return false
    }

    private fun folder(app: Context) = File(app.cacheDir, "updates")

    private fun open(url: String) = (URL(url).openConnection() as HttpURLConnection).apply {
        connectTimeout = 15_000
        readTimeout = 20_000
        setRequestProperty("User-Agent", AGENT)
    }

    private fun latest(): Release? {
        val c = open(BuildConfig.UPDATES)
        try {
            if (c.responseCode != 200) throw IOException("${c.responseCode}")
            val assets = JSONObject(c.inputStream.bufferedReader().use { it.readText() }).getJSONArray("assets")
            for (i in 0 until assets.length()) {
                val a = assets.getJSONObject(i)
                val version = asset.matchEntire(a.getString("name"))?.groupValues?.get(1) ?: continue
                val digest = a.optString("digest")
                if (!digest.startsWith("sha256:")) continue
                return Release(version, a.getString("browser_download_url"), a.getLong("size"), digest.removePrefix("sha256:"))
            }
            return null
        } finally {
            c.disconnect()
        }
    }

    private suspend fun fetch(app: Context, r: Release) {
        progress = 0f
        state = State.Downloading
        val done = withContext(Dispatchers.IO) {
            val dir = folder(app)
            val target = File(dir, "${r.version}.apk")
            if (target.exists() && hash(target) == r.sha256) return@withContext target
            dir.deleteRecursively()
            dir.mkdirs()
            val part = File(dir, "${r.version}.part")
            val c = open(r.url)
            try {
                if (c.responseCode != 200) throw IOException("${c.responseCode}")
                c.inputStream.use { input ->
                    part.outputStream().use { output ->
                        val buffer = ByteArray(1 shl 16)
                        var total = 0L
                        while (true) {
                            val n = input.read(buffer)
                            if (n < 0) break
                            output.write(buffer, 0, n)
                            total += n
                            if (total > r.size) throw IOException("longer than published")
                            progress = total.toFloat() / r.size
                        }
                    }
                }
            } finally {
                c.disconnect()
            }
            if (hash(part) != r.sha256 || !part.renameTo(target)) {
                part.delete()
                null
            } else target
        }
        file = done
        if (done == null) failed("The downloaded file is damaged. Try again.") else state = State.Ready
    }

    private fun hash(file: File): String {
        val sha = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buffer = ByteArray(1 shl 16)
            while (true) {
                val n = input.read(buffer)
                if (n < 0) break
                sha.update(buffer, 0, n)
            }
        }
        return sha.digest().joinToString("") { "%02x".format(it) }
    }

    private fun install(app: Context) {
        val apk = file
        if (apk == null || !apk.exists()) {
            state = State.Unknown
            return check(app)
        }
        state = State.Installing
        Usage.count("update")
        scope.launch {
            try {
                withContext(Dispatchers.IO) {
                    val installer = app.packageManager.packageInstaller
                    // One left over from an earlier tap, when Android's question was never answered.
                    installer.mySessions.forEach { runCatching { installer.abandonSession(it.sessionId) } }
                    val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
                        setAppPackageName(app.packageName)
                        setSize(apk.length())
                        // From Android 12 an app that may install apps can update itself without a second question.
                        if (Build.VERSION.SDK_INT >= 31) setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
                    }
                    installer.openSession(installer.createSession(params)).use { session ->
                        session.openWrite("app", 0, apk.length()).use { out ->
                            apk.inputStream().use { it.copyTo(out) }
                            session.fsync(out)
                        }
                        prefs(app).edit(commit = true) { putBoolean("installing", true) }
                        val answer = Intent(app, UpdateReceiver::class.java).setAction(UpdateReceiver.RESULT)
                        val flags = PendingIntent.FLAG_UPDATE_CURRENT or if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
                        session.commit(PendingIntent.getBroadcast(app, 0, answer, flags).intentSender)
                    }
                }
            } catch (e: Exception) {
                if (e !is IOException && e !is SecurityException && e !is IllegalStateException) throw e
                Usage.error(e)
                failed("Android couldn't start the installation. Try again.")
            }
        }
    }

    /** What Android's installer says. Success needs no answer: the new version replaces this process. */
    internal fun answered(context: Context, intent: Intent) {
        when (val status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION ->
                IntentCompat.getParcelableExtra(intent, Intent.EXTRA_INTENT, Intent::class.java)?.let { context.startActivity(it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            PackageInstaller.STATUS_SUCCESS -> Unit
            else -> {
                prefs(context).edit { remove("installing") }
                // Abandoned sessions of earlier taps answer too; only the last one counts.
                if (state != State.Installing) return
                if (status == PackageInstaller.STATUS_FAILURE_ABORTED) state = State.Ready
                else failed(if (status == PackageInstaller.STATUS_FAILURE_STORAGE) "There isn't enough free space to install it." else "Android wouldn't install the update.")
            }
        }
    }

    /** First run of the new version: offers the way back, as Android doesn't let an app reopen itself. */
    internal fun replaced(context: Context) {
        folder(context).deleteRecursively()
        val p = prefs(context)
        if (!p.getBoolean("installing", false)) return
        p.edit { remove("installing"); remove("found") }
        val open = Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT < 29) return context.startActivity(open)
        val notices = NotificationManagerCompat.from(context)
        if (!notices.areNotificationsEnabled() || context.isTelevision()) {
            Toast.makeText(context, "VLC is updated to ${BuildConfig.VERSION_NAME}. You can open it again.", Toast.LENGTH_LONG).show()
            return
        }
        notices.createNotificationChannel(NotificationChannel("updates", "Updates", NotificationManager.IMPORTANCE_HIGH))
        try {
            notices.notify(
                "updates", 1,
                NotificationCompat.Builder(context, "updates")
                    .setSmallIcon(R.drawable.ic_notification)
                    .setContentTitle("VLC is updated to ${BuildConfig.VERSION_NAME}")
                    .setContentText("Tap to open it again")
                    .setContentIntent(PendingIntent.getActivity(context, 1, open, PendingIntent.FLAG_IMMUTABLE))
                    .setAutoCancel(true)
                    .setTimeoutAfter(10 * 60 * 1000)
                    .build(),
            )
        } catch (_: SecurityException) { }
    }
}

/** Hears from Android's installer, and that this app was replaced by a newer version. */
class UpdateReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            RESULT -> Updater.answered(context, intent)
            Intent.ACTION_MY_PACKAGE_REPLACED -> Updater.replaced(context)
        }
    }

    companion object {
        const val RESULT = "com.fcglitches.vlcredesign.UPDATE_RESULT"
    }
}
