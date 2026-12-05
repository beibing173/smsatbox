package com.smsatbox.app.ui

import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import android.widget.TextView
import androidx.recyclerview.widget.RecyclerView
import com.google.android.material.color.MaterialColors
import com.smsatbox.app.R
import com.smsatbox.app.data.Device
import com.smsatbox.app.data.SimSlot
import com.smsatbox.app.databinding.ItemDeviceBinding

/**
 * 设备列表适配器（Material 3 卡片）。
 *
 * 每张卡片内部再动态填充卡槽行（item_slot），
 * 因为一个设备挂几个模组是运行时才知道的。
 */
class DeviceAdapter(
    private val onEditSlot: (SimSlot) -> Unit
) : RecyclerView.Adapter<DeviceAdapter.VH>() {

    private val items = ArrayList<Device>()

    fun submit(list: List<Device>) {
        items.clear()
        items.addAll(list)
        notifyDataSetChanged()
    }

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
        val b = ItemDeviceBinding.inflate(
            LayoutInflater.from(parent.context), parent, false
        )
        return VH(b)
    }

    override fun getItemCount(): Int = items.size

    override fun onBindViewHolder(holder: VH, position: Int) {
        holder.bind(items[position])
    }

    inner class VH(private val b: ItemDeviceBinding) : RecyclerView.ViewHolder(b.root) {

        fun bind(dev: Device) {
            val ctx = b.root.context

            b.deviceName.text = dev.name

            // ── 在线 / 离线：状态点 + Chip 配色一起切换 ──
            if (dev.online) {
                b.onlineText.text = ctx.getString(R.string.device_online)
                b.onlineDot.setBackgroundResource(R.drawable.bg_status_dot_online)
                b.onlineText.setBackgroundResource(R.drawable.bg_tag_success)
                b.onlineText.setTextColor(
                    MaterialColors.getColor(b.root, R.attr.colorOnSuccessContainer, 0)
                )
            } else {
                b.onlineText.text = ctx.getString(R.string.device_offline)
                b.onlineDot.setBackgroundResource(R.drawable.bg_status_dot_offline)
                b.onlineText.setBackgroundResource(R.drawable.bg_tag_warning)
                b.onlineText.setTextColor(
                    MaterialColors.getColor(b.root, R.attr.colorOnWarningContainer, 0)
                )
            }

            b.firmwareText.text = "v${dev.firmwareVersion.ifEmpty { "-" }}"
            b.netModeText.text = when (dev.netMode) {
                "wifi" -> "WiFi"
                "4g" -> "4G 流量"
                else -> "离线"
            }
            b.ipText.text = dev.localIp.ifEmpty { "-" }
            b.rssiText.text = if (dev.wifiRssi < 0) "${dev.wifiRssi} dBm" else "-"

            // ── 卡槽列表 ──
            b.slotContainer.removeAllViews()
            val inflater = LayoutInflater.from(ctx)
            for (slot in dev.slots) {
                val slotView = inflater.inflate(R.layout.item_slot, b.slotContainer, false)
                bindSlot(slotView, slot)
                b.slotContainer.addView(slotView)
            }
        }

        /** 把卡槽数据绑到视图上，并接好点击事件。 */
        private fun bindSlot(view: View, slot: SimSlot) {
            val m = slot.module

            view.findViewById<TextView>(R.id.slotIndex).text = slot.slotIndex.toString()

            // 名称：优先备注
            view.findViewById<TextView>(R.id.slotNumber).text = slot.displayName

            // 运营商
            view.findViewById<TextView>(R.id.slotCarrier).text =
                m.carrier.ifEmpty { slot.carrier.ifEmpty { "未知运营商" } }

            // 信号
            val signalText = when {
                !m.present -> "无模组"
                !m.hasSignal -> "无信号"
                else -> "${m.signalDbm ?: slot.signalDbm} dBm · ${m.signalLevel}/4"
            }
            view.findViewById<TextView>(R.id.slotSignal).text = signalText

            // 套餐 / 状态描述
            view.findViewById<TextView>(R.id.slotPlan).text = buildString {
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
            view.setOnClickListener { onEditSlot(slot) }
        }
    }
}
