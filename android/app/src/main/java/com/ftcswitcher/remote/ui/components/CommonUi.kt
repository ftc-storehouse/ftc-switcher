package com.ftcswitcher.remote.ui.components

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.ui.theme.FtcColors

enum class BadgeTone { NEUTRAL, OK, AG, WARN, ERR, RUN, FAST }

@Composable
fun FtcCard(
    title: String,
    modifier: Modifier = Modifier,
    trailing: (@Composable () -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit
) {
    FtcCard(modifier = modifier) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = title,
                color = FtcColors.Text,
                fontSize = 13.5.sp,
                fontWeight = FontWeight.Bold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f)
            )
            if (trailing != null) {
                Spacer(Modifier.width(8.dp))
                trailing()
            }
        }
        content()
    }
}

@Composable
fun FtcCard(
    modifier: Modifier = Modifier,
    onClick: (() -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit
) {
    val cardMod = if (onClick != null) modifier.fillMaxWidth().clickable(onClick = onClick) else modifier.fillMaxWidth()
    Surface(
        modifier = cardMod,
        shape = RoundedCornerShape(14.dp),
        color = FtcColors.Card,
        border = BorderStroke(1.dp, FtcColors.Border)
    ) {
        Column(modifier = Modifier.padding(14.dp), content = content)
    }
}

@Composable
fun FtcRowItem(
    title: String,
    subtitle: String,
    active: Boolean = false,
    highlight: Boolean = active,
    trailing: (@Composable () -> Unit)? = null
) {
    Surface(
        modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp),
        shape = RoundedCornerShape(11.dp),
        color = if (highlight) FtcColors.Accent.copy(alpha = 0.12f) else FtcColors.Surface,
        border = BorderStroke(1.dp, if (highlight) FtcColors.Accent else FtcColors.Border.copy(alpha = 0.8f))
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = title,
                    color = FtcColors.Text,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 13.5.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
                if (subtitle.isNotBlank()) {
                    Spacer(Modifier.height(2.dp))
                    Text(
                        text = subtitle,
                        color = FtcColors.Muted,
                        fontSize = 11.5.sp,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
            if (trailing != null) trailing()
        }
    }
}

@Composable
fun FtcBadge(text: String, tone: BadgeTone = BadgeTone.NEUTRAL, modifier: Modifier = Modifier) {
    val (bg, fg, border) = when (tone) {
        BadgeTone.OK -> Triple(FtcColors.Cx.copy(alpha = 0.16f), FtcColors.CxSoft, FtcColors.Cx.copy(alpha = 0.4f))
        BadgeTone.AG -> Triple(FtcColors.Ag.copy(alpha = 0.16f), FtcColors.AgSoft, FtcColors.Ag.copy(alpha = 0.4f))
        BadgeTone.WARN -> Triple(FtcColors.Warn.copy(alpha = 0.16f), FtcColors.WarnSoft, FtcColors.Warn.copy(alpha = 0.4f))
        BadgeTone.ERR -> Triple(FtcColors.Err.copy(alpha = 0.16f), FtcColors.ErrSoft, FtcColors.Err.copy(alpha = 0.45f))
        BadgeTone.RUN -> Triple(FtcColors.Accent.copy(alpha = 0.22f), Color(0xFF93C5FD), FtcColors.Accent.copy(alpha = 0.5f))
        BadgeTone.FAST -> Triple(FtcColors.Fast.copy(alpha = 0.18f), FtcColors.FastSoft, FtcColors.Fast.copy(alpha = 0.45f))
        BadgeTone.NEUTRAL -> Triple(FtcColors.CardAlt, FtcColors.Muted, FtcColors.Border)
    }
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(999.dp),
        color = bg,
        border = BorderStroke(1.dp, border)
    ) {
        Text(
            text = text,
            color = fg,
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp)
        )
    }
}

@Composable
fun QuotaProgressBar(label: String, percent: Double?, baseColor: Color) {
    Column(modifier = Modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(bottom = 3.dp),
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Text(label, color = FtcColors.Muted, fontSize = 11.sp)
            Text(percent?.let { "${it.toInt()}%" } ?: "--", color = FtcColors.Text, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
        }
        QuotaProgressBar(percent, baseColor)
    }
}

@Composable
fun QuotaProgressBar(percent: Double?, baseColor: Color) {
    val pct = (percent ?: 0.0).coerceIn(0.0, 100.0)
    val fillColor = when {
        percent == null -> baseColor.copy(alpha = 0.4f)
        pct <= 10.0 -> FtcColors.Err
        pct < 30.0 -> FtcColors.Warn
        else -> baseColor
    }
    Box(
        modifier = Modifier
            .fillMaxWidth()
            .height(7.dp)
            .clip(RoundedCornerShape(999.dp))
            .background(FtcColors.CodeBg)
    ) {
        Box(
            modifier = Modifier
                .fillMaxWidth((pct / 100.0).toFloat())
                .height(7.dp)
                .clip(RoundedCornerShape(999.dp))
                .background(fillColor)
        )
    }
}

@Composable
fun SmallActionButton(
    text: String,
    color: Color = FtcColors.Accent,
    contentColor: Color = Color.White,
    enabled: Boolean = true,
    containerColor: Color = color,
    onClick: () -> Unit
) {
    Button(
        onClick = onClick,
        enabled = enabled,
        shape = RoundedCornerShape(9.dp),
        colors = ButtonDefaults.buttonColors(
            containerColor = containerColor,
            contentColor = contentColor,
            disabledContainerColor = FtcColors.CardAlt,
            disabledContentColor = FtcColors.Muted
        ),
        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
        modifier = Modifier.height(34.dp)
    ) {
        Text(text = text, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
fun SmallOutlineButton(
    text: String,
    borderColor: Color = FtcColors.Border,
    textColor: Color = FtcColors.Text,
    enabled: Boolean = true,
    onClick: () -> Unit
) {
    OutlinedButton(
        onClick = onClick,
        enabled = enabled,
        shape = RoundedCornerShape(9.dp),
        border = BorderStroke(1.dp, borderColor),
        contentPadding = PaddingValues(horizontal = 11.dp, vertical = 6.dp),
        modifier = Modifier.height(34.dp)
    ) {
        Text(text = text, fontSize = 12.sp, color = textColor, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
fun StatusDot(online: Boolean) {
    Box(
        modifier = Modifier
            .size(9.dp)
            .clip(CircleShape)
            .background(if (online) FtcColors.Cx else FtcColors.Warn)
    )
}

@Composable
fun PillChip(
    text: String,
    selected: Boolean = false,
    accent: Color = FtcColors.Accent,
    onClick: () -> Unit
) {
    Surface(
        modifier = Modifier.clickable(onClick = onClick),
        shape = RoundedCornerShape(999.dp),
        color = if (selected) accent.copy(alpha = 0.18f) else FtcColors.Surface,
        border = BorderStroke(1.dp, if (selected) accent else FtcColors.Border)
    ) {
        Text(
            text = text,
            color = if (selected) FtcColors.Text else FtcColors.Muted,
            fontSize = 11.5.sp,
            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp)
        )
    }
}

fun formatSessionStatus(status: String): Pair<String, BadgeTone> = when (status.lowercase()) {
    "running" -> "运行中" to BadgeTone.RUN
    "completed" -> "已完成" to BadgeTone.OK
    "failed" -> "失败" to BadgeTone.ERR
    "stopped" -> "已停止" to BadgeTone.WARN
    else -> "就绪" to BadgeTone.NEUTRAL
}

fun shortFolderName(path: String): String {
    val trimmed = path.trimEnd('\\', '/')
    val idx = maxOf(trimmed.lastIndexOf('\\'), trimmed.lastIndexOf('/'))
    return if (idx >= 0 && idx + 1 < trimmed.length) trimmed.substring(idx + 1) else trimmed.ifBlank { path }
}
