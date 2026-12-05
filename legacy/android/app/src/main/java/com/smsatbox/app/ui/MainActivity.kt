package com.smsatbox.app.ui

import android.annotation.SuppressLint
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.WindowInsetsController
import androidx.appcompat.app.AppCompatActivity
import androidx.fragment.app.Fragment
import com.smsatbox.app.Prefs
import com.smsatbox.app.R
import com.smsatbox.app.databinding.ActivityMainBinding
import com.smsatbox.app.notify.Notifier
import com.google.android.material.color.DynamicColors

/**
 * 主界面：Material 3 底部导航（消息 / 设备 / 设置）。
 *
 * ── M3 要点 ────────────────────────────────────────────────────────────
 *  · 底部导航用 NavigationBarView（BottomNavigationView）的 M3 样式，
 *    选中项是 secondaryContainer 药丸指示器
 *  · 全局 FAB 由 Fragment 决定是否显示（消息页 = 刷新，其它页隐藏）
 *  · 动态配色在 SmsatApp 里统一开启，这里不再重复处理
 */
class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding

    private val messagesFragment by lazy { MessagesFragment() }
    private val devicesFragment by lazy { DevicesFragment() }
    private val esimFragment by lazy { EsimFragment() }
    private val settingsFragment by lazy { SettingsFragment() }

    /** 当前 Tab，用于夜间模式重建 Activity 后恢复 */
    private var currentTab: Int = TAB_MESSAGES

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // 未登录直接回登录页（正常流程下 LoginActivity 才是入口）
        if (!Prefs.isLoggedIn) {
            goLogin()
            return
        }

        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        setupNav()
        setupFab()
        applySystemBarStyle()

        // 注意：切换深浅主题会让 AppCompat 重建 Activity。
        // 必须把当前 Tab 存进 savedInstanceState，否则重建后
        // 内容区回到默认页、而底部导航还停在上一次的选中项。
        val restoreTab = savedInstanceState?.getInt(KEY_CURRENT_TAB, TAB_MESSAGES)
            ?: TAB_MESSAGES
        switchTab(restoreTab)
        val menuId = tabToMenuId(restoreTab)
        if (menuId != 0) binding.navView.selectedItemId = menuId

        // 请求通知权限（Android 13+ 才有这个运行时权限）
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && !Notifier.hasPermission(this)) {
            requestPermissions(arrayOf(android.Manifest.permission.POST_NOTIFICATIONS), 1001)
        }
    }

    private fun goLogin() {
        startActivity(Intent(this, LoginActivity::class.java))
        finish()
    }

    override fun onNewIntent(intent: Intent?) {
        super.onNewIntent(intent)
        // 从通知点击进入：切到消息页
        if (intent?.hasExtra("message_id") == true) {
            switchTab(TAB_MESSAGES)
        }
    }

    override fun onResume() {
        super.onResume()
        // 登录态失效则回到登录页
        if (!Prefs.isLoggedIn && !isFinishing) {
            goLogin()
        }
    }

    private fun setupNav() {
        binding.navView.setOnItemSelectedListener { item ->
            when (item.itemId) {
                R.id.nav_messages -> { switchTab(TAB_MESSAGES); true }
                R.id.nav_devices -> { switchTab(TAB_DEVICES); true }
                R.id.nav_settings -> { switchTab(TAB_SETTINGS); true }
                else -> false
            }
        }
    }

    /**
     * 全局 FAB。
     *
     * 只有消息页需要「刷新」，其余页面隐藏 —— 隐藏用 scale + fade 动画，
     * 避免直接 GONE 造成布局跳变（M3 动效要求）。
     */
    private fun setupFab() {
        binding.fab.setOnClickListener {
            when (currentTab) {
                TAB_MESSAGES -> (currentFragment as? MessagesFragment)?.refresh()
                TAB_DEVICES -> (currentFragment as? DevicesFragment)?.refresh()
                else -> Unit
            }
        }
    }

    /** 显示 / 隐藏 FAB，供 Fragment 在切换时调用 */
    fun setFabVisible(visible: Boolean) {
        if (!::binding.isInitialized) return
        if (visible) {
            binding.fab.show()
        } else {
            binding.fab.hide()
        }
    }

    /** 当前展示的 Fragment，用于 FAB 分发刷新动作 */
    private val currentFragment: Fragment?
        get() = supportFragmentManager.findFragmentById(R.id.container)

    /**
     * Tab 序号 -> 底部导航菜单项 id。
     * eSIM 已不在底部导航里，返回 0 表示「不选中任何项」。
     */
    private fun tabToMenuId(tab: Int): Int = when (tab) {
        TAB_DEVICES -> R.id.nav_devices
        TAB_SETTINGS -> R.id.nav_settings
        TAB_ESIM -> 0
        else -> R.id.nav_messages
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putInt(KEY_CURRENT_TAB, currentTab)
    }

    private fun switchTab(tab: Int) {
        currentTab = tab
        val fragment: Fragment = when (tab) {
            TAB_DEVICES -> devicesFragment
            TAB_ESIM -> esimFragment
            TAB_SETTINGS -> settingsFragment
            else -> messagesFragment
        }
        supportFragmentManager.beginTransaction()
            .replace(R.id.container, fragment)
            .commitAllowingStateLoss()

        // FAB：只有消息页和设备页可以刷新
        setFabVisible(tab == TAB_MESSAGES || tab == TAB_DEVICES)
    }

    /** 设置页里点「eSIM 管理」时调用 */
    fun openEsim() {
        try {
            switchTab(TAB_ESIM)
            // eSIM 不在底部导航里，清掉选中态避免误导
            binding.navView.menu.findItem(R.id.nav_settings)?.isChecked = false
        } catch (e: Exception) {
            com.google.android.material.snackbar.Snackbar
                .make(binding.root, "打开 eSIM 页面失败：" + e.message,
                    com.google.android.material.snackbar.Snackbar.LENGTH_LONG)
                .show()
        }
    }

    /** eSIM 页点返回时调用：回到设置页并恢复底部导航选中态 */
    fun openSettings() {
        switchTab(TAB_SETTINGS)
        binding.navView.selectedItemId = R.id.nav_settings
    }

    /** 系统返回键：在 eSIM 页时先回设置页，而不是直接退出 App */
    @Suppress("DEPRECATION")
    override fun onBackPressed() {
        if (currentTab == TAB_ESIM) {
            openSettings()
        } else {
            super.onBackPressed()
        }
    }

    /** 状态栏 / 导航栏图标明暗：由当前实际生效的日夜模式决定（系统已自动切换资源）。 */
    @SuppressLint("InlinedApi")
    private fun applySystemBarStyle() {
        val isLight = isLightThemeNow()
        val controller = window.insetsController
        if (controller != null) {
            val appearance = if (isLight) {
                WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
                        WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
            } else 0
            controller.setSystemBarsAppearance(appearance, appearance)
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility =
                if (isLight) View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR else 0
        }
    }

    /** 当前解析后的主题是否为浅色（系统日夜模式已由 AppCompatDelegate 接管）。 */
    private fun isLightThemeNow(): Boolean {
        val mode = resources.configuration.uiMode and
                android.content.res.Configuration.UI_MODE_NIGHT_MASK
        return mode != android.content.res.Configuration.UI_MODE_NIGHT_YES
    }

    companion object {
        const val TAB_MESSAGES = 0
        const val TAB_DEVICES = 1
        const val TAB_ESIM = 2
        const val TAB_SETTINGS = 3

        /** Activity 重建后恢复当前页用 */
        const val KEY_CURRENT_TAB = "smsatbox_current_tab"
    }
}
