package com.smsatbox.app.ui

import android.os.Bundle
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import com.google.android.material.color.MaterialColors
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.google.android.material.snackbar.Snackbar
import com.smsatbox.app.R
import com.smsatbox.app.data.ApiClient
import com.smsatbox.app.data.SimSlot
import com.smsatbox.app.databinding.FragmentDevicesBinding
import kotlinx.coroutines.launch
import com.google.android.material.R as mdc

/**
 * 设备页：在线状态、固件版本、各 4G 模组的完整状态，支持编辑备注与隐藏卡槽。
 *
 * M3 要点：
 *  · 大标题 TopAppBar（Large，随滚动收起）
 *  · 设备卡片 MaterialCardView（16dp 圆角）
 *  · 信息格用色调容器小卡
 *  · 卡槽编辑改用 MaterialAlertDialogBuilder + TextInputLayout + MaterialSwitch
 *    （替代原来手搓的 AlertDialog + 裸 EditText）
 */
class DevicesFragment : Fragment() {

    private var _binding: FragmentDevicesBinding? = null
    private val binding get() = _binding!!

    private val api = ApiClient()
    private lateinit var adapter: DeviceAdapter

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

        adapter = DeviceAdapter(onEditSlot = { slot -> showSlotEditor(slot) })
        binding.recycler.layoutManager = LinearLayoutManager(requireContext())
        binding.recycler.adapter = adapter
        binding.recycler.itemAnimator = null

        binding.swipeRefresh.setColorSchemeColors(
            MaterialColors.getColor(binding.root, mdc.attr.colorPrimary)
        )
        binding.swipeRefresh.setProgressBackgroundColorSchemeColor(
            MaterialColors.getColor(binding.root, mdc.attr.colorSurfaceContainerHigh)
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
                adapter.submit(devices)
                binding.emptyText.visibility =
                    if (devices.isEmpty()) View.VISIBLE else View.GONE
            } catch (e: Exception) {
                if (isAdded) showSnack(e.message ?: getString(R.string.load_failed))
            } finally {
                if (_binding != null) binding.swipeRefresh.isRefreshing = false
            }
        }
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
        val corner = resources.getDimension(R.dimen.corner_small)

        val container = android.widget.LinearLayout(ctx).apply {
            orientation = android.widget.LinearLayout.VERTICAL
            setPadding(pad, gap, pad, 0)
        }

        /** 复用：造一个 M3 outlined 输入框 */
        fun makeOutlinedField(label: String, value: String, phone: Boolean):
                Pair<com.google.android.material.textfield.TextInputLayout, android.widget.EditText> {
            val layout = com.google.android.material.textfield.TextInputLayout(
                ctx, null, mdc.attr.textInputOutlinedStyle
            ).apply {
                this.hint = label
                boxBackgroundMode =
                    com.google.android.material.textfield.TextInputLayout.BOX_BACKGROUND_OUTLINE
                setBoxCornerRadii(corner, corner, corner, corner)
            }
            // ⚠ 不要给 EditText 设 hint。
            //
            // TextInputLayout 的浮动标签已经占用了「提示文字」的位置。
            // 如果 EditText 自己也设了 hint，输入框为空时会同时显示
            // 浮动标签和 EditText 的 hint，两段文字叠在一起 ——
            // 这就是之前看到的「重叠字体」。
            //
            // 正确做法：TextInputLayout.hint = 标签（会浮动到上方），
            //          EditText 不设 hint。
            val edit = android.widget.EditText(ctx).apply {
                setText(value)
                inputType = if (phone) android.text.InputType.TYPE_CLASS_PHONE
                else android.text.InputType.TYPE_CLASS_TEXT
                isSingleLine = true
            }
            layout.addView(edit)
            return layout to edit
        }

        // 备注
        val (remarkLayout, remarkInput) = makeOutlinedField(
            getString(R.string.slot_remark),
            slot.remark,
            phone = false
        )
        container.addView(remarkLayout)

        // 号码（与上一个框留出间距）
        val (numberLayout, numberInput) = makeOutlinedField(
            getString(R.string.slot_number),
            slot.phoneNumber,
            phone = true
        )
        numberLayout.setPadding(0, gap, 0, 0)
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
            setTextColor(MaterialColors.getColor(this, mdc.attr.colorOnSurfaceVariant))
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
