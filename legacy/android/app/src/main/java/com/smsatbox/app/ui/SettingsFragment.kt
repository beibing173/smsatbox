package com.smsatbox.app.ui

import android.content.Intent
import android.os.Bundle
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.google.android.material.snackbar.Snackbar
import com.smsatbox.app.BuildConfig
import com.smsatbox.app.Prefs
import com.smsatbox.app.R
import com.smsatbox.app.ThemeApplier
import com.smsatbox.app.ThemeMode
import com.smsatbox.app.databinding.FragmentSettingsBinding
import com.smsatbox.app.update.ApkInstaller
import com.smsatbox.app.update.UpdateChecker
import kotlinx.coroutines.launch

/**
 * 设置页：连接信息、外观主题、消息通知、独立升级、退出登录。
 *
 * M3 要点：
 *  · 每个分组一张 MaterialCardView（描边样式，低强调）
 *  · 主题选择用 Filter Chip 组（替代旧 RadioButton）
 *  · 通知开关用 MaterialSwitch
 *  · 所有对话框走 MaterialAlertDialogBuilder（28dp 圆角）
 *  · 提示统一 Snackbar
 */
class SettingsFragment : Fragment() {

    private var _binding: FragmentSettingsBinding? = null
    private val binding get() = _binding!!

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentSettingsBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)

        // FAB 在设置页无意义
        (activity as? MainActivity)?.setFabVisible(false)

        // eSIM 管理入口（从底部导航移到这里）
        binding.esimEntryBtn.setOnClickListener {
            (activity as? MainActivity)?.openEsim()
        }

        binding.serverValue.text = Prefs.serverUrl.ifEmpty { getString(R.string.settings_not_configured) }
        binding.tokenValue.text = maskToken(Prefs.token)
        binding.userValue.text = Prefs.userName.ifEmpty { getString(R.string.settings_dash) }
        binding.currentVersion.text = "v${BuildConfig.APP_VERSION}"

        // 主题选择（三档：跟随系统 / 深色 / 浅色）—— Chip 单选
        binding.themeChips.check(
            when (Prefs.themeMode) {
                ThemeMode.DARK -> R.id.theme_dark
                ThemeMode.LIGHT -> R.id.theme_light
                else -> R.id.theme_system
            }
        )
        // ── 动态取色开关 ──────────────────────────────────────────
        //
        // Android 12 以下系统没有这个能力，开关置灰并说明原因，
        // 避免用户以为坏了。
        val monetAvailable = com.google.android.material.color.DynamicColors
            .isDynamicColorAvailable()

        binding.monetSwitch.isChecked = Prefs.monetEnabled && monetAvailable
        binding.monetSwitch.isEnabled = monetAvailable

        if (!monetAvailable) {
            binding.monetHint.text = getString(R.string.settings_monet_unavailable)
        }

        binding.monetSwitch.setOnCheckedChangeListener { _, checked ->
            if (Prefs.monetEnabled == checked) return@setOnCheckedChangeListener

            Prefs.monetEnabled = checked

            // 动态取色在 Application 层应用，改完必须重建 Activity 才生效。
            // 用 recreate() 而不是手动重组，保证所有页面一致。
            requireActivity().recreate()
        }

        binding.themeChips.setOnCheckedStateChangeListener { _, checkedIds ->
            val mode = when (checkedIds.firstOrNull()) {
                R.id.theme_dark -> ThemeMode.DARK
                R.id.theme_light -> ThemeMode.LIGHT
                else -> ThemeMode.SYSTEM
            }
            if (mode == Prefs.themeMode) return@setOnCheckedStateChangeListener
            ThemeApplier.set(requireContext(), mode)
            showSnack("${getString(R.string.settings_theme)}：${ThemeApplier.label(mode)}")
        }

        // 通知开关
        binding.notifySwitch.isChecked = Prefs.notifyEnabled
        binding.notifySwitch.setOnCheckedChangeListener { _, checked ->
            Prefs.notifyEnabled = checked
        }

        binding.updateButton.setOnClickListener { checkUpdate() }
        binding.logoutButton.setOnClickListener { confirmLogout() }

        // 上次崩溃日志（只在真有记录时显示按钮）
        setupCrashLog()
    }

    // ------------------------------------------------------------------
    // 独立升级：直连 GitHub Release API，绝不经过 Server
    // ------------------------------------------------------------------
    private fun checkUpdate() {
        binding.updateButton.isEnabled = false
        binding.updateButton.text = getString(R.string.update_checking)

        lifecycleScope.launch {
            try {
                val release = UpdateChecker.fetchLatest()
                when {
                    release == null -> {
                        showSnack(getString(R.string.update_no_release))
                    }
                    !UpdateChecker.isNewer(release.version) -> {
                        showSnack(getString(R.string.update_latest) + "（v${BuildConfig.APP_VERSION}）")
                    }
                    else -> {
                        showUpdateDialog(release.version, release.body, release.apkAsset()?.downloadUrl)
                    }
                }
            } catch (e: Exception) {
                showSnack(e.message ?: getString(R.string.update_failed))
            } finally {
                if (_binding != null) {
                    binding.updateButton.isEnabled = true
                    binding.updateButton.text = getString(R.string.settings_check_update)
                }
            }
        }
    }

    private fun showUpdateDialog(version: String, notes: String, url: String?) {
        if (url == null) {
            MaterialAlertDialogBuilder(requireContext())
                .setTitle("${getString(R.string.update_available)} v$version")
                .setMessage(R.string.update_no_apk)
                .setPositiveButton(R.string.got_it, null)
                .show()
            return
        }
        MaterialAlertDialogBuilder(requireContext())
            .setTitle("${getString(R.string.update_available)} v$version")
            .setMessage(notes.take(600).ifEmpty { getString(R.string.update_default_notes) })
            .setPositiveButton(R.string.update_download) { _, _ -> downloadAndInstall(url) }
            .setNegativeButton(R.string.update_later, null)
            .show()
    }

    private fun downloadAndInstall(url: String) {
        val ctx = requireContext()

        // 没有「安装未知应用」权限时先引导授权
        if (!ApkInstaller.canInstall(ctx)) {
            MaterialAlertDialogBuilder(ctx)
                .setTitle(R.string.update_need_permission_title)
                .setMessage(R.string.update_need_permission_message)
                .setPositiveButton(R.string.update_grant) { _, _ ->
                    ApkInstaller.openInstallPermission(ctx)
                }
                .setNegativeButton(R.string.cancel, null)
                .show()
            return
        }

        // 用 MaterialAlertDialog + Material 进度条替代已废弃的 ProgressDialog
        val progressBar = com.google.android.material.progressindicator.LinearProgressIndicator(ctx).apply {
            max = 100
            progress = 0
            isIndeterminate = false
            val pad = resources.getDimensionPixelSize(R.dimen.space_6)
            setPadding(pad, pad, pad, pad)
        }

        val dialog = MaterialAlertDialogBuilder(ctx)
            .setTitle(R.string.update_downloading)
            .setView(progressBar)
            .setCancelable(false)
            .setNegativeButton(R.string.cancel, null)
            .create()

        var canceled = false
        dialog.setOnDismissListener { canceled = true }
        dialog.show()

        lifecycleScope.launch {
            try {
                val apk = ApkInstaller.download(ctx, url, "smsatbox.apk") { done, total ->
                    if (total > 0 && !canceled) {
                        val pct = ((done * 100) / total).toInt()
                        if (isAdded) {
                            requireActivity().runOnUiThread { progressBar.progress = pct }
                        }
                    }
                }
                if (dialog.isShowing) dialog.dismiss()
                if (!canceled) ApkInstaller.install(ctx, apk)
            } catch (e: Exception) {
                if (dialog.isShowing) dialog.dismiss()
                showSnack(e.message ?: getString(R.string.update_failed))
            }
        }
    }

    // ------------------------------------------------------------------

    /**
     * 上次崩溃日志。
     *
     * 只有真的存在 <files>/crash/last-crash.txt 时才显示按钮 ——
     * 没崩溃过的人看不到这个入口，不会困惑。
     */
    private fun setupCrashLog() {
        val btn = binding.crashLogButton
        val file = java.io.File(requireContext().filesDir, "crash/last-crash.txt")

        if (!file.exists()) {
            btn.visibility = android.view.View.GONE
            return
        }

        btn.visibility = android.view.View.VISIBLE
        btn.setOnClickListener {
            val text = try {
                file.readText()
            } catch (e: Throwable) {
                getString(R.string.crash_none)
            }

            MaterialAlertDialogBuilder(requireContext())
                .setTitle(getString(R.string.crash_dialog_title))
                .setMessage(text)
                .setPositiveButton(android.R.string.ok, null)
                .setNeutralButton(getString(R.string.crash_dialog_copy)) { _, _ ->
                    val cm = requireContext()
                        .getSystemService(android.content.Context.CLIPBOARD_SERVICE)
                            as android.content.ClipboardManager
                    cm.setPrimaryClip(
                        android.content.ClipData.newPlainText("crash", text)
                    )
                    showSnack(getString(R.string.crash_dialog_copy) + " ✓")
                }
                .setNegativeButton(R.string.crash_clear) { _, _ ->
                    file.delete()
                    btn.visibility = android.view.View.GONE
                }
                .show()
        }
    }

    private fun confirmLogout() {
        MaterialAlertDialogBuilder(requireContext())
            .setTitle(R.string.settings_logout_title)
            .setMessage(R.string.settings_logout_message)
            .setPositiveButton(R.string.settings_logout) { _, _ ->
                Prefs.clearSession()
                val intent = Intent(requireContext(), LoginActivity::class.java)
                intent.flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TASK
                startActivity(intent)
            }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }

    private fun maskToken(token: String): String {
        if (token.isEmpty()) return getString(R.string.settings_not_configured)
        return if (token.length <= 12) "••••••"
        else "${token.take(6)}••••${token.takeLast(4)}"
    }

    private fun showSnack(message: String) {
        if (!isAdded || _binding == null) return
        Snackbar.make(binding.root, message, Snackbar.LENGTH_SHORT).show()
    }

    override fun onDestroyView() {
        super.onDestroyView()
        _binding = null
    }
}
