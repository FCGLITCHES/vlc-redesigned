package com.fcglitches.vlcredesign

import android.content.Context
import android.os.Build
import android.webkit.MimeTypeMap
import androidx.core.net.toUri
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import java.security.SecureRandom
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

/**
 * Anonymous usage and errors, only after the user said yes ([Settings.shareUsage]). Counts which parts of the app are
 * used and keeps the kind and place of errors. Names come from the code, never from the user's files, links or texts;
 * an error's message is left out because it can hold a path. What is sent is listed on [PRIVACY_PAGE].
 */
object Usage {
    const val ASK = "ask"
    const val YES = "yes"
    const val NO = "no"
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
    private var report: Report? = null // null while the user hasn't said yes
    private var watching = false
    private val name = Regex("[a-z0-9][a-z0-9.-]{0,39}")

    /** Follows the user's answer: starts counting, or stops and forgets everything not yet sent and the random number. */
    @Synchronized
    fun follow(context: Context, answer: String) {
        app = context.applicationContext
        val allowed = answer == YES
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
    }

    /** A file or stream that would not play: the player's own name for the reason, and the kind of file. */
    fun cantPlay(id: String?, reason: String) {
        if (synchronized(this) { report == null }) return
        val kind = when {
            id == null -> "other"
            id.startsWith("content:") || id.startsWith("file:") ->
                runCatching { app.contentResolver.getType(id.toUri()) }.getOrNull()?.let(MimeTypeMap.getSingleton()::getExtensionFromMimeType) ?: "other"
            else -> "stream"
        }
        count("cant-play.$kind")
        add(Problem("PlaybackException.$reason", emptyList(), false, 1))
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
    }

    /** The app leaves the screen, and Android may end it at any time from here on. */
    fun leave() {
        if (synchronized(this) { report == null }) return
        worker.execute { save(); send() }
    }

    @Synchronized
    private fun save() {
        val r = report ?: return
        runCatching { file.writeText(json(r).toString()) }
    }

    private fun json(r: Report) = JSONObject()
        .put("id", r.id)
        .put("events", JSONObject(r.events as Map<*, *>))
        .put("errors", JSONArray(r.errors.map { JSONObject().put("type", it.type).put("at", JSONArray(it.at)).put("n", it.n).put("fatal", it.fatal) }))

    private fun load(): Report? = runCatching {
        if (!file.exists()) return null
        val o = JSONObject(file.readText())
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
        val body = json(sent)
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
