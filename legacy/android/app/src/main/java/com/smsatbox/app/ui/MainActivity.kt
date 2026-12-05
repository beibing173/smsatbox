package com.smsatbox.app.ui

import android.annotation.SuppressLint
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.WindowInsetsController
import androidx.appcompat.app.AppCompatActivity
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.updatePadding
import androidx.fragment.app.Fragment
import com.google.android.material.snackbar.Snackbar
import com.smsatbox.app.Prefs
import com.smsatbox.app.R
import com.smsatbox.app.databinding.ActivityMainBinding
import com.smsatbox.app.notify.Notifier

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

        // ── 系统栏适配 ────────────────────────────────────────────────
        // 让内容延伸到状态栏下面，再由各页自己用 insets 留出空间。
        // 不加这一步的话：
        //   · Android 15+ 强制 edge-to-edge，顶栏会被状态栏压住
        //   · 各版本的 statusBarColor 表现不一致
        // 统一交给 WindowCompat 处理，下面再分发 insets 给内容区和导航栏。
        WindowCompat.setDecorFitsSystemWindows(window, false)

        // 状态栏图标明暗跟随主题（浅色主题用深色图标）
        applySystemBarAppearance()

        // 未登录直接回登录页（正常流程下 LoginActivity 才是入口）
        if (!Prefs.isLoggedIn) {
            goLogin()
            return
        }

        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        // 系统栏 insets 分发（必须在 setContentView 之后）
        applyInsets()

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
            Snackbar.make(
                binding.root,
                "打开 eSIM 页面失败：" + e.message,
                Snackbar.LENGTH_LONG
            ).show()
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

    // ── 系统栏 insets 分发 ────────────────────────────────────────────

    /**
     * 把状态栏 / 导航栏的高度分发给对应容器。
     *
     * 为什么在 Activity 层统一做而不是每个 Fragment 自己做：
     *   ① 四个页面都需要，重复写四遍容易漏
     *   ② Fragment 切换时 inset 值不变，Activity 层监听一次就够
     *   ③ Fragment 自己处理容易出现「A 页设了、B 页忘了」的不一致
     *
     * 分发给谁：
     *   · container（Fragment 容器）→ 顶部 padding = 状态栏高度
     *     Fragment 里的 AppBar 会自动被推下来，大标题不会被遮挡
     *   · navView（底部导航）→ 底部 padding = 导航栏手势/三键高度
     *     FAB 也跟着上移，不会压在导航栏上
     */
    private fun applyInsets() {
        ViewCompat.setOnApplyWindowInsetsListener(binding.root) { v, insets ->
            val bars = insets.getInsets(
                WindowInsetsCompat.Type.systemBars() or
                WindowInsetsCompat.Type.displayCutout()
            )

            // 内容区顶部留出状态栏
            binding.container.updatePadding(top = bars.top)

            // 底部导航栏留出手势条 / 三键区
            binding.navView.updatePadding(bottom = bars.bottom)

            // 顶部导航栏和大标题跟着上移
            insets
        }

        ViewCompat.requestApplyInsets(binding.root)
    }

    /**
     * 状态栏图标明暗。
     *
     * 浅色主题下状态栏背景是浅色的，图标必须是深色才看得见；
     * 深色主题反过来。跟随当前主题的 colorSurface 亮度决定。
     */
    private fun applySystemBarAppearance() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return

        val attrs = intArrayOf(com.google.android.material.R.attr.colorSurface)
        val ta = obtainStyledAttributes(attrs)
        val surface = ta.getColor(0, android.graphics.Color.WHITE)
        ta.recycle()

        // 计算亮度，决定图标用深色还是浅色
        val isLight = isColorLight(surface)

        val controller = window.insetsController ?: return
        var appearance = 0

        if (isLight) {
            appearance = appearance or
                WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
                WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
        }

        controller.setSystemBarsAppearance(
            appearance,
            WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
            WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
        )
    }

    /** 判断颜色是否偏亮（用于决定系统栏图标颜色）。 */
    private fun isColorLight(color: Int): Boolean {
        val r = (color shr 16) and 0xFF
        val g = (color shr 8) and 0xFF
        val b = color and 0xFF
        // 感知亮度公式（人眼对绿色最敏感）
        val luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0
        return luminance > 0.5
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
