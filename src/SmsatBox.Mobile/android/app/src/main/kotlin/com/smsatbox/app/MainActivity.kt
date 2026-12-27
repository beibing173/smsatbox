package com.smsatbox.app

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel

class MainActivity : FlutterActivity() {
    private fun wallpaperAccent(): Long? = if (Build.VERSION.SDK_INT >= 31)
        getColor(android.R.color.system_accent1_600).toLong() and 0xFFFFFFFFL else null

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        val prefs = getSharedPreferences("smsatbox_prefs", MODE_PRIVATE)
        val channel = MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "smsatbox/mobile")
        channel.setMethodCallHandler { call, result ->
            when (call.method) {
                "load" -> result.success(mapOf(
                    "server_url" to prefs.getString("server_url", ""),
                    "server_kind" to prefs.getString("server_kind", "center"),
                    "access_token" to prefs.getString("access_token", ""),
                    "theme_mode" to prefs.getString("theme_mode", "system"),
                    "notify_enabled" to prefs.getBoolean("notify_enabled", true),
                    "auto_check_update" to prefs.getBoolean("auto_check_update", true),
                    "user_name" to prefs.getString("user_name", ""),
                    "last_username" to prefs.getString("last_username", ""),
                    "last_message_id" to prefs.getInt("last_message_id", 0),
                    "accent" to wallpaperAccent(),
                    "monet_enabled" to prefs.getBoolean("monet_enabled", true),
                    "accent_hex" to prefs.getString("accent_hex", ""),
                    "color_style" to prefs.getString("color_style", "tinted"),
                    "glass_mode" to prefs.getString("glass_mode", "standard"),
                    "page_motion" to prefs.getString("page_motion", "fade"),
                ))
                "wallpaperAccent" -> result.success(wallpaperAccent())
                "store" -> {
                    val editor = prefs.edit()
                    for ((key, value) in call.arguments as Map<*, *>) {
                        if (key !is String) continue
                        when (value) {
                            is String -> editor.putString(key, value)
                            is Boolean -> editor.putBoolean(key, value)
                            is Int -> editor.putInt(key, value)
                        }
                    }
                    editor.apply()
                    result.success(null)
                }
                "notificationPermission" -> {
                    if (Build.VERSION.SDK_INT >= 33
                        && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                    ) requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1001)
                    result.success(null)
                }
                "notify" -> {
                    val id = call.argument<Int>("id") ?: 0
                    val title = call.argument<String>("title").orEmpty()
                    val content = call.argument<String>("content").orEmpty()
                    publishNotification(id, title, content)
                    result.success(null)
                }
                "openUrl" -> {
                    val url = Uri.parse(call.argument<String>("url").orEmpty())
                    try {
                        startActivity(Intent(Intent.ACTION_VIEW, url))
                        result.success(null)
                    } catch (_: ActivityNotFoundException) {
                        result.error("no_app", "没有可用于打开链接的应用", null)
                    }
                }
                else -> result.notImplemented()
            }
        }
    }

    private fun publishNotification(id: Int, title: String, content: String) {
        if (Build.VERSION.SDK_INT >= 33
            && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return
        val manager = getSystemService(NotificationManager::class.java)
        val channelId = "smsatbox_messages"
        val builder = if (Build.VERSION.SDK_INT >= 26) {
            manager.createNotificationChannel(NotificationChannel(channelId, "短信与来电", NotificationManager.IMPORTANCE_DEFAULT))
            Notification.Builder(this, channelId)
        } else {
            @Suppress("DEPRECATION")
            Notification.Builder(this)
        }
        val intent = Intent(this, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val pending = PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE)
        manager.notify(id, builder
            .setSmallIcon(android.R.drawable.stat_notify_chat)
            .setContentTitle(title)
            .setContentText(content)
            .setStyle(Notification.BigTextStyle().bigText(content))
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setContentIntent(pending)
            .setAutoCancel(true)
            .build())
    }
}
