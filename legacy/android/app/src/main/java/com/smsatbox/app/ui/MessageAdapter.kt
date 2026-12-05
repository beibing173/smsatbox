package com.smsatbox.app.ui

import android.graphics.Color
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.recyclerview.widget.RecyclerView
import com.google.android.material.color.MaterialColors
import com.google.android.material.R as mdc
import com.smsatbox.app.R
import com.smsatbox.app.data.Message
import com.smsatbox.app.databinding.ItemMessageBinding
import java.text.SimpleDateFormat
import java.util.Locale
import java.util.TimeZone

/**
 * 消息列表适配器（Material 3 卡片）。
 *
 * 交互：
 *  · 有验证码 → 验证码块（primaryContainer）一点即复制
 *  · 「复制内容」→ TextButton
 *  · 「标为已读」→ 仅未读时出现
 *  · 未读 → M3 primary 圆点 + 卡片容器色略作强调
 *
 * 颜色全部走 MaterialColors.getColor(view, ?attr/…) 取值，
 * 这样动态配色（Monet）换色时卡片文字也能跟着变，
 * 不能像旧代码那样用 ContextCompat.getColor 取固定色值。
 */
class MessageAdapter(
    private val onCopyCode: (String) -> Unit,
    private val onCopyContent: (String) -> Unit,
    private val onMarkRead: (Message) -> Unit
) : RecyclerView.Adapter<MessageAdapter.VH>() {

    private val items = ArrayList<Message>()

    /** 提交新数据；用 DiffUtil 简化的「整体替换」保持简单，列表仅百余条 */
    fun submit(list: List<Message>) {
        items.clear()
        items.addAll(list)
        notifyDataSetChanged()
    }

    /** 当前列表内容（筛选时由 Fragment 读取） */
    fun current(): List<Message> = items

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): VH {
        val binding = ItemMessageBinding.inflate(
            LayoutInflater.from(parent.context), parent, false
        )
        return VH(binding)
    }

    override fun getItemCount(): Int = items.size

    override fun onBindViewHolder(holder: VH, position: Int) {
        holder.bind(items[position])
    }

    inner class VH(private val b: ItemMessageBinding) : RecyclerView.ViewHolder(b.root) {

        fun bind(msg: Message) {
            val ctx = b.root.context

            b.senderText.text = msg.title
            b.slotTag.text = msg.slotLabel

            // ── 类型标签：来电用 warning 色，短信用中性色 ──
            // ⚠ nonTransitiveRClass=true：com.smsatbox.app.R.attr 只含**本模块**声明的属性，
            //   colorWarning / colorSuccess… 在 values/attrs.xml 里 → 用 R.attr
            //   colorOnSurfaceVariant 等由 material 库声明   → 用 mdc.R.attr
            //   getColor 带默认值，属性缺失也不会抛异常。
            if (msg.isCall) {
                b.kindTag.text = ctx.getString(R.string.kind_call)
                b.kindTag.setTextColor(
                    MaterialColors.getColor(b.root, R.attr.colorWarning, Color.BLACK)
                )
                b.bodyText.text = ctx.getString(R.string.kind_missed_call)
            } else {
                b.kindTag.text = ctx.getString(R.string.kind_sms)
                b.kindTag.setTextColor(
                    MaterialColors.getColor(
                        b.root, mdc.R.attr.colorOnSurfaceVariant, Color.BLACK
                    )
                )
                b.bodyText.text = msg.content
            }

            b.timeText.text = formatTime(msg.receivedAt)

            // ── 验证码块 ──
            val code = msg.code
            if (!code.isNullOrEmpty()) {
                b.codeChip.visibility = View.VISIBLE
                b.codeText.text = code
                b.codeChip.setOnClickListener { onCopyCode(code) }
            } else {
                b.codeChip.visibility = View.GONE
                b.codeChip.setOnClickListener(null)
            }

            // ── 未读指示：M3 primary 圆点 ──
            b.unreadDot.visibility = if (msg.isRead) View.GONE else View.VISIBLE

            // ── 操作按钮 ──
            b.copyButton.setOnClickListener { onCopyContent(msg.content) }
            b.readButton.visibility = if (msg.isRead) View.GONE else View.VISIBLE
            b.readButton.setOnClickListener { onMarkRead(msg) }

            // 整卡点击也复制验证码（有验证码时），否则复制正文
            b.messageCard.setOnClickListener {
                if (!code.isNullOrEmpty()) onCopyCode(code) else onCopyContent(msg.content)
            }
        }

        /** 把 UTC ISO 时间转成本地「今天 HH:mm」/「MM-dd HH:mm」 */
        private fun formatTime(iso: String): String {
            return try {
                val parser = SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss'Z'", Locale.US).apply {
                    timeZone = TimeZone.getTimeZone("UTC")
                }
                val date = parser.parse(iso) ?: return iso
                val out = SimpleDateFormat("HH:mm", Locale.getDefault())
                val sameDay = SimpleDateFormat("yyyyMMdd", Locale.getDefault())
                    .format(date) == SimpleDateFormat("yyyyMMdd", Locale.getDefault())
                    .format(java.util.Date())
                if (sameDay) "今天 ${out.format(date)}"
                else SimpleDateFormat("MM-dd HH:mm", Locale.getDefault()).format(date)
            } catch (e: Exception) {
                iso
            }
        }
    }
}
