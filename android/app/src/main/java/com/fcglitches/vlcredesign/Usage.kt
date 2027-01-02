package com.fcglitches.vlcredesign

import android.app.ActivityManager
import android.app.ApplicationExitInfo
import android.content.Context
import android.hardware.display.DisplayManager
import android.os.Build
import android.os.SystemClock
import android.view.Display
import android.webkit.MimeTypeMap
import androidx.core.content.edit
import androidx.core.net.toUri
import com.fcglitches.vlcredesign.playback.Fault
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.SecureRandom
import java.util.Locale
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import kotlin.math.ceil
import kotlin.math.roundToInt

/**
 * Telemetry: anonymous usage and errors, on until the user turns it off ([Settings.telemetry]). Counts which parts of the app are
 * used, keeps the kind and place of errors, and says what kind of device it runs on. Names come from the code, never from the user's files, links or texts;
 * an error's message is left out because it can hold a path. What is sent is listed on [PRIVACY_PAGE].
 */
object Usage {
    const val PRIVACY_PAGE = "${BuildConfig.SITE}/privacy"

    private class Problem(val type: String, val at: List<String>, val fatal: Boolean, var n: Int)
    private class Report(val id: String) {
        val events = LinkedHashMap<String, Int>()
        val errors = ArrayList<Problem>()
    }

    private lateinit var app: Context
    private val file by lazy { File(app.noBackupFilesDir, "usage.json") }
    private val worker = Executors.newSingleThreadScheduledExecutor { Thread(it, "usage").apply { isDaemon = true } }
    private var timer: ScheduledFuture<*>? = null
    private var report: Report? = null // null while telemetry is off, or the user hasn't been told yet
    private var watching = false
    private var device: JSONObject? = null // left out until the user has been told about it
    private var entered = 0L
    private var lastUsed: String? = null
    private var saving = false
    private val name = Regex("[a-z0-9][a-z0-9.-]{0,39}")

    /** Follows the setting: starts counting, or stops and forgets everything not yet sent and the random number. */
    @Synchronized
    fun follow(context: Context, settings: Settings) {
        app = context.applicationContext
        // An emulator is somebody's test, not a person: it only reports to a test server.
        val test = Build.HARDWARE in setOf("ranchu", "goldfish") && BuildConfig.SITE == "https://vlc.youssefbenaida.com"
        val allowed = settings.telemetry && settings.telemetryShown && !test
        device = if (allowed && settings.telemetryDeviceShown) device ?: runCatching { describe() }.getOrNull() else null
        if (allowed == (report != null)) return
        timer?.cancel(false)
        timer = null
        if (!allowed) {
            report = null
            file.delete()
            return
        }
        report = load() ?: Report(ByteArray(16).also(SecureRandom()::nextBytes).joinToString("") { "%02x".format(it) })
        timer = worker.scheduleWithFixedDelay(::send, 20, 1800, TimeUnit.SECONDS)
        worker.execute { runCatching { endings() } }
        if (entered == 0L) entered = SystemClock.elapsedRealtime()
        if (watching) return
        watching = true
        val next = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { thread, error ->
            runCatching { error(error, fatal = true); save() }
            next?.uncaughtException(thread, error)
        }
    }

    /** One more use of a part of the app. [event] is always a fixed name from the code. */
    @Synchronized
    fun count(event: String) {
        val r = report ?: return
        if (event !in r.events && (r.events.size >= 200 || !name.matches(event))) return
        r.events[event] = minOf(10_000, (r.events[event] ?: 0) + 1)
        if (event != "library-empty") lastUsed = event // that one is found, not used
        saveSoon()
    }

    /** An app that ends in a decoder doesn't get to save: what led to it has to be in the file by then. */
    @Synchronized
    private fun saveSoon() {
        if (saving) return
        saving = true
        worker.schedule({
            synchronized(this) { saving = false }
            save()
        }, 3, TimeUnit.SECONDS)
    }

    /** A file or stream that would not play: the player's own name for the reason, and the kind of file. */
    fun cantPlay(id: String?, fault: Fault) {
        if (synchronized(this) { report == null }) return
        val kind = when {
            id == null -> "other"
            id.startsWith("content:") || id.startsWith("file:") ->
                runCatching { app.contentResolver.getType(id.toUri()) }.getOrNull()?.let(MimeTypeMap.getSingleton()::getExtensionFromMimeType) ?: "other"
            else -> "stream"
        }
        count("cant-play.$kind")
        add(Problem("PlaybackException.${fault.name}", fault.about, false, 1))
    }

    fun error(error: Throwable, fatal: Boolean = false) {
        var root = error
        repeat(20) { root = root.cause ?: root }
        val at = root.stackTrace.take(12).map { "${it.className}.${it.methodName}".replace(Regex("[^A-Za-z0-9_.$<>`|+-]"), "_").takeLast(160) + if (it.lineNumber > 0) ":${it.lineNumber.coerceAtMost(999_999)}" else "" }
        add(Problem(root.javaClass.name.replace(Regex("[^A-Za-z0-9_.$]"), "_").take(100), at, fatal, 1))
    }

    @Synchronized
    private fun add(p: Problem) {
        val r = report ?: return
        val known = r.errors.firstOrNull { it.type == p.type && it.fatal == p.fatal && it.at == p.at }
        if (known != null) known.n = minOf(10_000, known.n + p.n) else if (r.errors.size < 20) r.errors += p
        saveSoon()
    }

    /** The app is on the screen. */
    @Synchronized
    fun enter() {
        entered = SystemClock.elapsedRealtime()
    }

    /** The app leaves the screen, and Android may end it at any time from here on. */
    fun leave() {
        synchronized(this) {
            if (report == null) return
            val last = lastUsed
            val minutes = (SystemClock.elapsedRealtime() - entered) / 60_000
            if (entered > 0) count("session." + if (minutes < 1) "under-1m" else if (minutes < 10) "1-10m" else if (minutes < 60) "10-60m" else "over-1h")
            if (last != null) count("last.$last")
            entered = 0
            lastUsed = last
        }
        worker.execute { save(); send() }
    }

    /** Ends the app itself can't see: Android keeps a note of them. Only those since the last look. */
    private fun endings() {
        if (Build.VERSION.SDK_INT < 30) return
        val seen = app.getSharedPreferences("usage", Context.MODE_PRIVATE)
        val since = seen.getLong("ended", 0)
        val all = app.getSystemService(ActivityManager::class.java).getHistoricalProcessExitReasons(null, 0, 10)
        seen.edit { putLong("ended", maxOf(since, all.maxOfOrNull { it.timestamp } ?: System.currentTimeMillis())) }
        val last = synchronized(this) { lastUsed.also { lastUsed = null } }
        if (since == 0L) return
        val inUse = ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND_SERVICE
        var bad = false
        for (end in all) if (end.timestamp > since) when {
            end.reason == ApplicationExitInfo.REASON_CRASH_NATIVE -> { count("ended.badly"); bad = true }
            end.reason == ApplicationExitInfo.REASON_ANR -> { count("ended.frozen"); bad = true }
            end.reason == ApplicationExitInfo.REASON_LOW_MEMORY && end.importance <= inUse -> { count("ended.memory"); bad = true }
        }
        if (bad && last != null) count("last.$last")
        synchronized(this) { lastUsed = null }
    }

    /** What the phone or TV is. Nothing that belongs to this one alone: no serial number, name or identifier. */
    private fun describe(): JSONObject {
        val memory = ActivityManager.MemoryInfo().also { app.getSystemService(ActivityManager::class.java).getMemoryInfo(it) }
        val screen = app.getSystemService(DisplayManager::class.java).getDisplay(Display.DEFAULT_DISPLAY)
        val o = JSONObject()
            .put("arch", Build.SUPPORTED_ABIS.firstOrNull())
            .put("maker", Build.MANUFACTURER)
            .put("model", Build.MODEL)
            .put("cores", Runtime.getRuntime().availableProcessors())
            .put("ram", ceil(memory.totalMem / 1e9).toInt())
            .put("lang", Locale.getDefault().toLanguageTag())
            .put("kind", "apk")
        if (Build.VERSION.SDK_INT >= 31) o.put("cpu", "${Build.SOC_MANUFACTURER} ${Build.SOC_MODEL}")
        screen?.let {
            o.put("screen", "${it.mode.physicalWidth}x${it.mode.physicalHeight}").put("hz", it.mode.refreshRate.roundToInt())
            @Suppress("DEPRECATION") // its successor asks for Android 14
            o.put("hdr", it.hdrCapabilities?.supportedHdrTypes?.isNotEmpty() == true)
        }
        return o
    }

    @Synchronized
    private fun save() {
        val r = report ?: return
        runCatching { file.writeText(json(r).toString()) }
    }

    private fun json(r: Report) = JSONObject()
        .put("id", r.id)
        .put("last", lastUsed)
        .put("events", JSONObject(r.events as Map<*, *>))
        .put("errors", JSONArray(r.errors.map { JSONObject().put("type", it.type).put("at", JSONArray(it.at)).put("n", it.n).put("fatal", it.fatal) }))

    private fun load(): Report? = runCatching {
        if (!file.exists()) return null
        val o = JSONObject(file.readText())
        lastUsed = o.optString("last").ifEmpty { null }
        Report(o.getString("id")).apply {
            o.getJSONObject("events").let { e -> e.keys().forEach { events[it] = e.getInt(it) } }
            o.getJSONArray("errors").let { a ->
                for (i in 0 until a.length()) a.getJSONObject(i).let { p ->
                    val at = p.getJSONArray("at")
                    errors += Problem(p.getString("type"), (0 until at.length()).map(at::getString), p.getBoolean("fatal"), p.getInt("n"))
                }
            }
        }
    }.getOrNull()

    private fun send() {
        val sent = synchronized(this) {
            val r = report ?: return
            if (r.events.isEmpty() && r.errors.isEmpty()) return
            report = Report(r.id)
            r
        }
        val about = synchronized(this) { device }
        val body = json(sent)
            .apply { remove("last"); if (about != null) put("device", about) }
            .put("platform", if (app.isTelevision()) "tv" else "android")
            .put("version", BuildConfig.VERSION_NAME)
            .put("os", "Android ${Build.VERSION.RELEASE}".replace(Regex("[^A-Za-z0-9 ._-]"), "").take(40))
        val done = runCatching {
            val c = URL("${BuildConfig.SITE}/api/app").openConnection() as HttpURLConnection
            try {
                c.connectTimeout = 10_000
                c.readTimeout = 10_000
                c.doOutput = true
                c.setRequestProperty("Content-Type", "application/json")
                c.setRequestProperty("User-Agent", Updater.AGENT)
                c.outputStream.use { it.write(body.toString().toByteArray()) }
                // A report the server calls wrong would be wrong again next time.
                c.responseCode in 200..299 || c.responseCode == 400 || c.responseCode == 413
            } finally {
                c.disconnect()
            }
        }.getOrDefault(false)
        synchronized(this) {
            val r = report ?: return // the user said no meanwhile
            if (!done) {
                sent.events.forEach { (k, n) -> r.events[k] = minOf(10_000, (r.events[k] ?: 0) + n) }
                sent.errors.forEach(::add)
            }
            save()
        }
    }
}
