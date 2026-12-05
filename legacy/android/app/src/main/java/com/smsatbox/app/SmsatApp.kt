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

        // ── 全局崩溃捕获 ──────────────────────────────────────────
        // 把未捕获异常写到 files 目录，用户可以从「设置 → 导出日志」拿到。
        // 没有这个的话，闪退只能靠 adb logcat，普通用户根本没法反馈。
        installCrashHandler()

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

    /**
     * 安装全局未捕获异常处理器。
     *
     * 把崩溃堆栈写到 <files>/crash/last-crash.txt，下次启动时可读取。
     * 同时保留系统默认行为（让 App 正常退出，不要卡死）。
     */
    private fun installCrashHandler() {
        val default = Thread.getDefaultUncaughtExceptionHandler()

        Thread.setDefaultUncaughtExceptionHandler { thread, error ->
            try {
                val dir = java.io.File(filesDir, "crash")
                dir.mkdirs()

                val f = java.io.File(dir, "last-crash.txt")
                val sb = StringBuilder()
                sb.appendLine("时间：${java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.US).format(java.util.Date())}")
                sb.appendLine("线程：${thread.name}")
                sb.appendLine("版本：${versionLabel()}")
                sb.appendLine("设备：${Build.MANUFACTURER} ${Build.MODEL}  Android ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})")
                sb.appendLine()
                sb.appendLine(error.stackTraceToString())

                f.writeText(sb.toString())
            } catch (_: Throwable) {
                // 连写文件都失败就算了，别让处理本身再崩一次
            }

            // 交回系统默认处理，保持「应用已停止」的正常行为
            default?.uncaughtException(thread, error)
        }
    }

    /** 版本号字符串，写进崩溃日志便于对照。 */
    private fun versionLabel(): String = try {
        val info = packageManager.getPackageInfo(packageName, 0)
        @Suppress("DEPRECATION")
        "${info.versionName} (${info.versionCode})"
    } catch (_: Throwable) {
        "unknown"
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
