package com.smsatbox.app

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.os.Build
import com.google.android.material.color.DynamicColors

/**
 * SMSATBOX 应用入口。
 *
 * 职责：
 *  - 在最早时机应用主题（避免启动闪屏配色错误）
 *  - 开启 Material 3 动态配色（Android 12+ 从壁纸取色，低版本自动降级）
 *  - 创建 Android 8.0+ 必需的通知渠道
 *  - 持有全局单例（配置）
 */
class SmsatApp : Application() {

    companion object {
        const val CHANNEL_MESSAGES = "smsatbox_messages"
        lateinit var instance: SmsatApp
            private set
    }

    override fun onCreate() {
        super.onCreate()
        instance = this

        Prefs.init(this)

        // 主题必须在任何 Activity 创建前应用
        ThemeApplier.applySaved(this)

        // ── Material 3 动态配色（Monet）──────────────────────────────
        // Android 12(API 31)+ ：系统从壁纸派生调色板，覆盖主题里的
        //   colorPrimary / colorSurface / colorSecondary… 语义色。
        // Android 12 以下      ：isDynamicColorAvailable() 返回 false，
        //   本调用内部会直接跳过，界面自动使用 values/colors.xml
        //   里定义的固定品牌配色（即「低版本降级」）。
        // 用 applyToActivitiesIfAvailable 而不是逐 Activity 调用，
        // 是为了保证后续新增的任何 Activity 都自动带上动态配色。
        //
        // 尊重用户在设置页的开关：关掉就用 App 内置的固定色板。
        // Android 12 以下没有这个能力，开关自动失效。
        if (DynamicColors.isDynamicColorAvailable() && Prefs.monetEnabled) {
            DynamicColors.applyToActivitiesIfAvailable(this)
        }

        createNotificationChannel()
    }

    /** 注册消息通知渠道（Android 8.0+；低版本系统无需渠道，直接跳过） */
    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return

        val manager = getSystemService(NOTIFICATION_SERVICE) as? NotificationManager ?: return

        val channel = NotificationChannel(
            CHANNEL_MESSAGES,
            getString(R.string.channel_messages),
            NotificationManager.IMPORTANCE_HIGH
        ).apply {
            description = getString(R.string.channel_messages_desc)
            enableVibration(true)
            enableLights(true)
            // 通知灯颜色取自资源，跟随深浅主题（通知不进 Activity，取不到 ?attr）
            lightColor = getColor(R.color.notify_accent)
        }
        manager.createNotificationChannel(channel)
    }
}
