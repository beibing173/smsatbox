package com.smsatbox.app.ui

import android.os.Bundle
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import com.google.android.material.color.MaterialColors
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.google.android.material.snackbar.Snackbar
import com.smsatbox.app.R
import com.smsatbox.app.data.ApiClient
import com.smsatbox.app.data.Device
import com.smsatbox.app.data.SimSlot
import com.smsatbox.app.databinding.FragmentDevicesBinding
import kotlinx.coroutines.launch
import com.google.android.material.R as mdc

/**
 * 设备页：在线状态、固件版本、各 4G 模组的完整状态，支持编辑备注与隐藏卡槽。
 *
 * M3 要点：
 *  · 大标题 TopAppBar
 *  · 设备卡片 MaterialCardView（16dp 圆角）
 *  · 信息格用色调容器小卡
 *  · 卡槽编辑改用 MaterialAlertDialogBuilder + TextInputLayout + MaterialSwitch
 *    （替代原来手搓的 AlertDialog + 裸 EditText）
 */
class DevicesFragment : Fragment() {

    private var _binding: FragmentDevicesBinding? = null
    private val binding get() = _binding!!

    private val api = ApiClient()

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentDevicesBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)
        binding.swipeRefresh.setColorSchemeColors(
            MaterialColors.getColor(binding.root, mdc.R.attr.colorPrimary)
        )
        binding.swipeRefresh.setProgressBackgroundColorSchemeColor(
            MaterialColors.getColor(binding.root, mdc.R.attr.colorSurfaceContainerHigh)
        )
        binding.swipeRefresh.setOnRefreshListener { loadDevices() }
        loadDevices()
    }

    override fun onResume() {
        super.onResume()
        loadDevices()
        (activity as? MainActivity)?.setFabVisible(true)
    }

    /** 供 Activity 的 FAB 调用 */
    fun refresh() = loadDevices()

    private fun loadDevices() {
        lifecycleScope.launch {
            try {
                val devices = api.devices()
                render(devices)
            } catch (e: Exception) {
                if (isAdded) showSnack(e.message ?: getString(R.string.load_failed))
            } finally {
                if (_binding != null) binding.swipeRefresh.isRefreshing = false
            }
        }
    }

    private fun render(devices: List<Device>) {
        val ctx = requireContext()
        binding.deviceContainer.removeAllViews()
        binding.emptyText.visibility = if (devices.isEmpty()) View.VISIBLE else View.GONE
        if (devices.isEmpty()) return

        val inflater = LayoutInflater.from(ctx)
        for (dev in devices) {
            val card = com.smsatbox.app.databinding.ItemDeviceBinding
                .inflate(inflater, binding.deviceContainer, false)

            card.deviceName.text = dev.name
            card.onlineText.text = if (dev.online) {
                ctx.getString(R.string.device_online)
            } else {
                ctx.getString(R.string.device_offline)
            }
            // 在线/离线：状态点 + Chip 配色一起切换
            card.onlineDot.setBackgroundResource(
                if (dev.online) R.drawable.bg_status_dot_online
                else R.drawable.bg_status_dot_offline
            )
            if (dev.online) {
                card.onlineText.setBackgroundResource(R.drawable.bg_tag_success)
                card.onlineText.setTextColor(
                    MaterialColors.getColor(card.root, R.attr.colorOnSuccessContainer, 0))
            } else {
                card.onlineText.setBackgroundResource(R.drawable.bg_tag_warning)
                card.onlineText.setTextColor(
                    MaterialColors.getColor(card.root, R.attr.colorOnWarningContainer, 0))
            }

            card.firmwareText.text = "v${dev.firmwareVersion.ifEmpty { "-" }}"
            card.netModeText.text = when (dev.netMode) {
                "wifi" -> "WiFi"
                "4g" -> "4G 流量"
                else -> "离线"
            }
            card.ipText.text = dev.localIp.ifEmpty { "-" }
            card.rssiText.text = if (dev.wifiRssi < 0) "${dev.wifiRssi} dBm" else "-"

            // 卡槽列表
            card.slotContainer.removeAllViews()
            for (slot in dev.slots) {
                val slotView = inflater.inflate(R.layout.item_slot, card.slotContainer, false)
                bindSlot(slotView, slot)
                card.slotContainer.addView(slotView)
            }

            binding.deviceContainer.addView(card.root)
        }
    }

    /** 把卡槽数据绑到视图上，并接好点击事件。 */
    private fun bindSlot(view: View, slot: SimSlot) {
        val m = slot.module

        view.findViewById<android.widget.TextView>(R.id.slotIndex).text =
            slot.slotIndex.toString()

        // 名称：优先备注
        view.findViewById<android.widget.TextView>(R.id.slotNumber).text = slot.displayName

        // 运营商
        view.findViewById<android.widget.TextView>(R.id.slotCarrier).text =
            m.carrier.ifEmpty { slot.carrier.ifEmpty { "未知运营商" } }

        // 信号
        val signalText = when {
            !m.present -> "无模组"
            !m.hasSignal -> "无信号"
            else -> "${m.signalDbm ?: slot.signalDbm} dBm · ${m.signalLevel}/4"
        }
        view.findViewById<android.widget.TextView>(R.id.slotSignal).text = signalText

        // 套餐 / 状态描述
        val planView = view.findViewById<android.widget.TextView>(R.id.slotPlan)
        planView.text = buildString {
            if (slot.planExpireAt != null) {
                append("套餐至 ${slot.planExpireAt.take(10)}")
            } else {
                append(slot.planName.ifEmpty { "默认套餐" })
            }
            if (!slot.visible) append(" · 已隐藏")
        }

        // 隐藏状态视觉弱化
        view.alpha = if (slot.visible) 1f else 0.5f

        // 点击卡槽 → 编辑
        view.setOnClickListener { showSlotEditor(slot) }
    }

    /**
     * 卡槽编辑弹窗（Material 3）。
     *
     * 原来用手搓 LinearLayout + 裸 EditText，这里换成：
     *   · MaterialAlertDialogBuilder（28dp 圆角，M3 按钮样式）
     *   · TextInputLayout（outlined + 浮动标签）
     *   · MaterialSwitch
     */
    private fun showSlotEditor(slot: SimSlot) {
        val ctx = requireContext()
        val pad = resources.getDimensionPixelSize(R.dimen.space_6)
        val gap = resources.getDimensionPixelSize(R.dimen.space_4)

        val container = android.widget.LinearLayout(ctx).apply {
            orientation = android.widget.LinearLayout.VERTICAL
            setPadding(pad, gap, pad, 0)
        }

        // 备注
        val remarkLayout = com.google.android.material.textfield.TextInputLayout(
            ctx, null, com.google.android.material.R.attr.textInputOutlinedStyle
        ).apply {
            hint = getString(R.string.slot_remark)
            boxBackgroundMode =
                com.google.android.material.textfield.TextInputLayout.BOX_BACKGROUND_OUTLINE
            setBoxCornerRadii(
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small)
            )
        }
        val remarkInput = android.widget.EditText(ctx).apply {
            setText(slot.remark)
            setHint(R.string.slot_remark_hint)
            inputType = android.text.InputType.TYPE_CLASS_TEXT
            isSingleLine = true
        }
        remarkLayout.addView(remarkInput)
        container.addView(remarkLayout)

        // 号码
        val numberLayout = com.google.android.material.textfield.TextInputLayout(
            ctx, null, com.google.android.material.R.attr.textInputOutlinedStyle
        ).apply {
            hint = getString(R.string.slot_number)
            boxBackgroundMode =
                com.google.android.material.textfield.TextInputLayout.BOX_BACKGROUND_OUTLINE
            setBoxCornerRadii(
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small),
                resources.getDimension(R.dimen.corner_small)
            )
            // 与上方「备注」输入框留出间距，避免两个 outlined 框贴在一起
            val gapPx = resources.getDimensionPixelSize(R.dimen.space_4)
            setPadding(0, gapPx, 0, 0)
        }
        val numberInput = android.widget.EditText(ctx).apply {
            setText(slot.phoneNumber)
            setHint(R.string.slot_number_hint)
            inputType = android.text.InputType.TYPE_CLASS_PHONE
            isSingleLine = true
        }
        numberLayout.addView(numberInput)
        container.addView(numberLayout)

        // 是否在消息列表显示
        val visibleSwitch = com.google.android.material.materialswitch.MaterialSwitch(ctx).apply {
            text = getString(R.string.slot_visible)
            isChecked = slot.visible
            setPadding(0, gap, 0, 0)
        }
        container.addView(visibleSwitch)

        // 模组状态（只读）
        val info = android.widget.TextView(ctx).apply {
            text = buildString {
                val m = slot.module
                append("模组：").append(if (m.present) "已检测" else "未检测")
                append("\nSIM：").append(if (m.simReady) "就绪" else "未就绪")
                append("\n网络：").append(m.regText.ifEmpty { "未知" })
                if (m.lac.isNotEmpty()) {
                    append("\nLAC/小区：").append(m.lac).append(" / ").append(m.cellId)
                }
                if (m.imsi.isNotEmpty()) append("\nIMSI：").append(m.imsi)
                if (m.iccid.isNotEmpty()) append("\nICCID：").append(m.iccid)
                if (m.imei.isNotEmpty()) append("\nIMEI：").append(m.imei)
            }
            textSize = 11f
            setTextColor(MaterialColors.getColor(this, mdc.R.attr.colorOnSurfaceVariant))
            setPadding(0, gap, 0, 0)
            setLineSpacing(0f, 1.5f)
        }
        container.addView(info)

        MaterialAlertDialogBuilder(ctx)
            .setTitle(getString(R.string.slot_edit_title, slot.displayName))
            .setView(android.widget.ScrollView(ctx).apply { addView(container) })
            .setPositiveButton(R.string.save) { _, _ ->
                saveSlot(
                    slot,
                    remarkInput.text.toString().trim(),
                    numberInput.text.toString().trim(),
                    visibleSwitch.isChecked
                )
            }
            .setNegativeButton(R.string.cancel, null)
            .show()
    }

    private fun saveSlot(slot: SimSlot, remark: String, number: String, visible: Boolean) {
        lifecycleScope.launch {
            try {
                api.updateSlot(
                    slotId = slot.id,
                    remark = remark,
                    phoneNumber = number,
                    visible = visible,
                )
                if (isAdded) showSnack(getString(R.string.saved))
                loadDevices()
            } catch (e: Exception) {
                if (isAdded) showSnack(e.message ?: getString(R.string.action_failed))
            }
        }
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
