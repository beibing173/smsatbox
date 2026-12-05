package com.smsatbox.app.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Bundle
import android.view.LayoutInflater
import android.view.View
import android.view.ViewGroup
import androidx.fragment.app.Fragment
import androidx.lifecycle.lifecycleScope
import androidx.recyclerview.widget.LinearLayoutManager
import com.google.android.material.color.MaterialColors
import com.google.android.material.snackbar.Snackbar
import com.smsatbox.app.Prefs
import com.smsatbox.app.R
import com.smsatbox.app.data.ApiClient
import com.smsatbox.app.data.Message
import com.smsatbox.app.data.Stats
import com.smsatbox.app.databinding.FragmentMessagesBinding
import kotlinx.coroutines.launch
import com.google.android.material.R as mdc

/**
 * 消息页：短信 + 未接来电列表，支持验证码一键复制、下拉刷新、Chip 筛选。
 *
 * M3 要点：
 *  · 大标题 TopAppBar（CollapsingToolbarLayout Large）
 *  · 统计区 4 个 MaterialCardView（色调容器）
 *  · 筛选用 ChipGroup + Filter Chip（单选）
 *  · 列表项 MaterialCardView，圆角 16dp
 *  · 操作反馈用 Snackbar（而非 Toast）
 */
class MessagesFragment : Fragment() {

    private var _binding: FragmentMessagesBinding? = null
    private val binding get() = _binding!!

    private val api = ApiClient()
    private lateinit var adapter: MessageAdapter

    /** 全量数据，筛选在此基础上过滤，避免每次筛选都请求网络 */
    private var allMessages: List<Message> = emptyList()

    enum class Filter { ALL, UNREAD, CODE, CALL }

    private var filter: Filter = Filter.ALL

    override fun onCreateView(
        inflater: LayoutInflater,
        container: ViewGroup?,
        savedInstanceState: Bundle?
    ): View {
        _binding = FragmentMessagesBinding.inflate(inflater, container, false)
        return binding.root
    }

    override fun onViewCreated(view: View, savedInstanceState: Bundle?) {
        super.onViewCreated(view, savedInstanceState)

        adapter = MessageAdapter(
            onCopyCode = { code -> copyToClipboard(code) },
            onCopyContent = { text -> copyToClipboard(text) },
            onMarkRead = { msg -> markRead(msg) }
        )
        binding.recycler.layoutManager = LinearLayoutManager(requireContext())
        binding.recycler.adapter = adapter
        binding.recycler.itemAnimator = null          // 卡片列表避免刷新时闪烁
        binding.recycler.isNestedScrollingEnabled = false

        // 刷新指示器用 M3 主题色。
        // ⚠ nonTransitiveRClass=true：material 库的属性必须走 mdc.R.attr，
        //    本模块自定义属性（values/attrs.xml）才走 com.smsatbox.app.R.attr。
        binding.swipeRefresh.setColorSchemeColors(
            MaterialColors.getColor(binding.root, mdc.R.attr.colorPrimary)
        )
        binding.swipeRefresh.setProgressBackgroundColorSchemeColor(
            MaterialColors.getColor(binding.root, mdc.R.attr.colorSurfaceContainerHigh)
        )
        binding.swipeRefresh.setOnRefreshListener { loadMessages(showLoading = false) }

        setupFilters()

        loadMessages(showLoading = true)
    }

    /** Chip 单选筛选 */
    private fun setupFilters() {
        binding.filterChips.setOnCheckedStateChangeListener { _, checkedIds ->
            filter = when (checkedIds.firstOrNull()) {
                R.id.chipUnread -> Filter.UNREAD
                R.id.chipCode -> Filter.CODE
                R.id.chipCall -> Filter.CALL
                else -> Filter.ALL
            }
            applyFilter()
        }
    }

    override fun onResume() {
        super.onResume()
        loadMessages(showLoading = false)
        (activity as? MainActivity)?.setFabVisible(true)
    }

    /** 供 Activity 的 FAB 调用 */
    fun refresh() = loadMessages(showLoading = false)

    private fun loadMessages(showLoading: Boolean) {
        if (showLoading) binding.loading.visibility = View.VISIBLE
        lifecycleScope.launch {
            try {
                val stats = api.stats()
                val page = api.messages(limit = 100)
                renderStats(stats)
                allMessages = page.items
                applyFilter()
                // 记住最新的消息 ID，用于后续增量通知
                if (page.items.isNotEmpty()) {
                    Prefs.lastMessageId = maxOf(Prefs.lastMessageId, page.items.first().id)
                }
            } catch (e: Exception) {
                if (isAdded) showSnack(e.message ?: getString(R.string.load_failed))
            } finally {
                if (_binding != null) {
                    binding.loading.visibility = View.GONE
                    binding.swipeRefresh.isRefreshing = false
                }
            }
        }
    }

    /** 按当前 Chip 过滤并刷新列表 */
    private fun applyFilter() {
        val filtered = when (filter) {
            Filter.ALL -> allMessages
            Filter.UNREAD -> allMessages.filter { !it.isRead }
            Filter.CODE -> allMessages.filter { !it.code.isNullOrEmpty() }
            Filter.CALL -> allMessages.filter { it.isCall }
        }
        adapter.submit(filtered)
        binding.emptyText.visibility =
            if (filtered.isEmpty()) View.VISIBLE else View.GONE
    }

    private fun renderStats(s: Stats) {
        binding.statTotal.text = s.total.toString()
        binding.statUnread.text = s.unread.toString()
        binding.statToday.text = s.today.toString()
        binding.statCodes.text = s.codes.toString()
    }

    private fun markRead(msg: Message) {
        lifecycleScope.launch {
            try {
                api.markRead(msg.id, true)
                loadMessages(showLoading = false)
            } catch (e: Exception) {
                if (isAdded) showSnack(e.message ?: getString(R.string.action_failed))
            }
        }
    }

    private fun copyToClipboard(text: String) {
        if (text.isEmpty()) return
        val cm = requireContext()
            .getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        cm.setPrimaryClip(ClipData.newPlainText("SMSATBOX", text))
        showSnack("${getString(R.string.copied)}：$text")
    }

    /** M3 反馈统一用 Snackbar */
    private fun showSnack(message: String) {
        if (!isAdded || _binding == null) return
        Snackbar.make(binding.root, message, Snackbar.LENGTH_SHORT).show()
    }

    override fun onDestroyView() {
        super.onDestroyView()
        _binding = null
    }
}
