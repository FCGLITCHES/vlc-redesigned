package com.fcglitches.vlcredesign

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import androidx.core.content.ContextCompat

/** Android 17 lets an app reach other devices at home only after asking. Without the permission a stream from a NAS just times out. */
object LocalNetwork {
    fun mustAsk(context: Context, address: Uri): Boolean = Build.VERSION.SDK_INT >= 37 && isLocal(address.host) &&
        ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_LOCAL_NETWORK) != PackageManager.PERMISSION_GRANTED

    internal fun isLocal(host: String?): Boolean {
        val h = host?.trim('[', ']')?.lowercase()?.ifEmpty { null } ?: return false
        if (':' in h) return h.startsWith("fe8") || h.startsWith("fc") || h.startsWith("fd")
        val p = h.split('.').map { it.toIntOrNull() }
        if (p.size == 4 && p.all { it != null }) {
            val (a, b) = p.map { it!! }
            return a == 10 || (a == 172 && b in 16..31) || (a == 192 && b == 168) || (a == 169 && b == 254) || (a == 100 && b in 64..127)
        }
        return h != "localhost" && ('.' !in h || h.endsWith(".local") || h.endsWith(".lan") || h.endsWith(".home") || h.endsWith(".home.arpa") || h.endsWith(".internal"))
    }
}
