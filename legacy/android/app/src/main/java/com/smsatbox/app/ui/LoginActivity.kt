package com.smsatbox.app.ui

import android.annotation.SuppressLint
import android.content.Intent
import android.content.res.Configuration
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.WindowInsetsController
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.lifecycleScope
import com.smsatbox.app.Prefs
import com.smsatbox.app.R
import com.smsatbox.app.ThemeApplier
import com.smsatbox.app.ThemeMode
import com.smsatbox.app.data.ApiClient
import com.smsatbox.app.databinding.ActivityLoginBinding
import kotlinx.coroutines.launch

/**
 * 登录页 —— 应用的启动入口。
 *
 * 三项输入：中转平台地址 + 账号 + 密码。
 * 登录成功后服务端返回 JWT，保存在本地用于后续请求。
 *
 * Material 3 要点：
 *  · 输入框用 TextInputLayout（outlined + 浮动标签 + 前置图标）
 *  · 密码框带 password_toggle 眼睛图标
 *  · 主按钮 filled，主题切换 outlined
 *  · 校验错误通过 TextInputLayout.setError 就地提示，不弹 Toast
 */
class LoginActivity : AppCompatActivity() {

    private lateinit var binding: ActivityLoginBinding
    private val api = ApiClient()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityLoginBinding.inflate(layoutInflater)
        setContentView(binding.root)

        applySystemBarStyle()

        // 版本号只在设置页展示，登录页不再显示
        binding.serverInput.setText(Prefs.serverUrl)
        binding.usernameInput.setText(Prefs.lastUsername)
        binding.passwordInput.setText("")

        binding.loginButton.setOnClickListener { doLogin() }
        binding.themeButton.setOnClickListener { cycleTheme() }
        syncThemeButton()

        // 输入时清掉上一次的错误提示（M3 交互要求即时消除负反馈）
        listOf(binding.serverLayout, binding.usernameLayout, binding.passwordLayout)
            .forEach { layout ->
                layout.editText?.setOnFocusChangeListener { _, hasFocus ->
                    if (hasFocus) layout.error = null
                }
            }

        // 已有有效 Token → 静默验证后直接进主页
        if (Prefs.serverUrl.isNotEmpty() && Prefs.token.isNotEmpty()) {
            autoLogin()
        }
    }

    /** 已保存 Token，先验证有效性再决定是否直接进主页。 */
    private fun autoLogin() {
        setLoading(true)
        lifecycleScope.launch {
            try {
                val res = api.verify()
                val user = res.optJSONObject("user")
                if (user != null) {
                    Prefs.userName = user.optString("display_name")
                        .ifEmpty { user.optString("username") }
                    Prefs.userRole = user.optString("role", "member")
                }
                setLoading(false)
                goMain()
            } catch (e: Exception) {
                // Token 失效，留在登录页
                Prefs.clearSession()
                setLoading(false)
            }
        }
    }

    private fun doLogin() {
        val server = binding.serverInput.text?.toString()?.trim().orEmpty()
        val username = binding.usernameInput.text?.toString()?.trim().orEmpty()
        val password = binding.passwordInput.text?.toString() ?: ""

        // 就地校验：错误直接贴在对应输入框下，不用 Toast 打断
        if (server.isEmpty()) {
            binding.serverLayout.error = getString(R.string.login_server_required)
            binding.serverLayout.requestFocus()
            return
        }
        if (username.isEmpty()) {
            binding.usernameLayout.error = getString(R.string.login_username_required)
            binding.usernameLayout.requestFocus()
            return
        }
        if (password.isEmpty()) {
            binding.passwordLayout.error = getString(R.string.login_password_required)
            binding.passwordLayout.requestFocus()
            return
        }

        clearErrors()
        Prefs.serverUrl = server

        setLoading(true)

        lifecycleScope.launch {
            try {
                val res = api.login(username, password)

                val token = res.optString("access_token")
                if (token.isEmpty()) {
                    setLoading(false)
                    binding.passwordLayout.error = getString(R.string.login_no_token)
                    return@launch
                }
                Prefs.token = token

                val user = res.optJSONObject("user")
                if (user != null) {
                    Prefs.userName = user.optString("display_name")
                        .ifEmpty { user.optString("username") }
                    Prefs.userRole = user.optString("role", "member")
                }
                Prefs.lastUsername = username

                setLoading(false)
                goMain()
            } catch (e: Exception) {
                setLoading(false)
                val msg = e.message ?: ""
                val friendly = when {
                    msg.contains("401") || msg.contains("用户名或密码") ->
                        getString(R.string.login_bad_credentials)
                    msg.contains("403") -> getString(R.string.login_disabled)
                    else -> msg.ifEmpty { getString(R.string.login_connect_failed) }
                }
                // 凭据类错误贴到密码框，网络类错误贴到地址框
                if (msg.contains("401") || msg.contains("403")) {
                    binding.usernameLayout.error = friendly
                } else {
                    binding.serverLayout.error = friendly
                }
            }
        }
    }

    private fun goMain() {
        startActivity(Intent(this, MainActivity::class.java))
        finish()
    }

    private fun clearErrors() {
        binding.serverLayout.error = null
        binding.usernameLayout.error = null
        binding.passwordLayout.error = null
    }

    private fun setLoading(loading: Boolean) {
        binding.loginButton.isEnabled = !loading
        binding.loginButton.text = if (loading) {
            getString(R.string.login_verifying)
        } else {
            getString(R.string.login_button)
        }
        binding.progressBar.visibility = if (loading) View.VISIBLE else View.GONE
    }

    // ===== 主题 =====

    private fun syncThemeButton() {
        binding.themeButton.text = when (Prefs.themeMode) {
            ThemeMode.DARK -> getString(R.string.settings_theme_dark)
            ThemeMode.LIGHT -> getString(R.string.settings_theme_light)
            ThemeMode.SYSTEM -> getString(R.string.settings_theme_system)
        }
    }

    private fun cycleTheme() {
        val next = when (Prefs.themeMode) {
            ThemeMode.SYSTEM -> ThemeMode.DARK
            ThemeMode.DARK -> ThemeMode.LIGHT
            ThemeMode.LIGHT -> ThemeMode.SYSTEM
        }
        ThemeApplier.set(this, next)
        syncThemeButton()
    }

    @SuppressLint("InlinedApi")
    private fun applySystemBarStyle() {
        val isLight = isLightThemeNow()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.insetsController?.let { c ->
                val mask = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS or
                        WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS
                c.setSystemBarsAppearance(if (isLight) mask else 0, mask)
            }
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility =
                if (isLight) View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR else 0
        }
    }

    private fun isLightThemeNow(): Boolean {
        val mode = resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK
        return mode != Configuration.UI_MODE_NIGHT_YES
    }
}
