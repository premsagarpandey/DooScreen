package com.dooscreen.client

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ActivityInfo
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.hardware.usb.UsbAccessory
import android.hardware.usb.UsbManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.viewModels
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.dooscreen.client.ui.ConnectScreen
import com.dooscreen.client.ui.DooScreenViewModel
import com.dooscreen.client.ui.MonitorScreen
import com.dooscreen.client.ui.theme.DooScreenTheme

class MainActivity : ComponentActivity() {
    private val viewModel: DooScreenViewModel by viewModels()
    private val usbDetachReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (intent.action == UsbManager.ACTION_USB_ACCESSORY_DETACHED) {
                viewModel.disconnect()
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        WindowCompat.setDecorFitsSystemWindows(window, false)
        window.setBackgroundDrawable(ColorDrawable(Color.BLACK))

        val filter = IntentFilter(UsbManager.ACTION_USB_ACCESSORY_DETACHED)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            registerReceiver(usbDetachReceiver, filter, RECEIVER_NOT_EXPORTED)
        } else {
            registerReceiver(usbDetachReceiver, filter)
        }
        handleAccessoryIntent(intent)

        setContent {
            DooScreenTheme {
                val state by viewModel.uiState.collectAsState()

                LaunchedEffect(state.shouldCloseApp) {
                    if (state.shouldCloseApp) {
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
                            finishAndRemoveTask()
                        } else {
                            finish()
                        }
                    }
                }

                LaunchedEffect(state.keepScreenOn, state.isInMonitorMode, state.immersiveFullScreen, state.orientation) {
                    requestedOrientation = when (state.orientation) {
                        "Landscape" -> ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
                        "ReverseLandscape" -> ActivityInfo.SCREEN_ORIENTATION_REVERSE_LANDSCAPE
                        else -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
                    }

                    if (state.keepScreenOn && state.isInMonitorMode) {
                        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    } else {
                        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    }
                    setImmersiveMode(state.isInMonitorMode && state.immersiveFullScreen)
                }

                if (state.isInMonitorMode) {
                    MonitorScreen(
                        state = state,
                        onSurfaceAvailable = viewModel::onSurfaceAvailable,
                        onSurfaceDestroyed = viewModel::onSurfaceDestroyed,
                        onCycleScaleMode = viewModel::cycleScaleMode,
                        onCycleOrientation = viewModel::cycleOrientation,
                        onToggleOverlay = viewModel::toggleOverlay,
                        onDisconnect = viewModel::disconnect
                    )
                } else {
                    ConnectScreen(
                        state = state,
                        onConnect = viewModel::connect,
                        onDisconnect = viewModel::disconnect,
                        onToggleSettings = viewModel::setSettingsVisible,
                        onCycleScaleMode = viewModel::cycleScaleMode,
                        onCycleOrientation = viewModel::cycleOrientation,
                        onSetKeepScreenOn = viewModel::setKeepScreenOn,
                        onSetImmersiveFullScreen = viewModel::setImmersiveFullScreen,
                        onToggleOverlay = viewModel::toggleOverlay,
                        onOpenUsbTethering = ::openUsbTetheringSettings,
                        onApprovePairing = viewModel::approvePairing,
                        onRejectPairing = viewModel::rejectPairing,
                        onForgetPairedHosts = viewModel::forgetPairedHosts,
                        onOpenDeveloperLink = ::openDeveloperLink
                    )
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleAccessoryIntent(intent)
    }

    override fun onDestroy() {
        try { unregisterReceiver(usbDetachReceiver) } catch (_: Throwable) {}
        super.onDestroy()
    }

    private fun handleAccessoryIntent(intent: Intent?) {
        val usbManager = getSystemService(USB_SERVICE) as? UsbManager ?: return
        val fromIntent = if (intent?.action == UsbManager.ACTION_USB_ACCESSORY_ATTACHED) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                intent.getParcelableExtra(UsbManager.EXTRA_ACCESSORY, UsbAccessory::class.java)
            } else {
                @Suppress("DEPRECATION")
                intent.getParcelableExtra(UsbManager.EXTRA_ACCESSORY)
            }
        } else null

        val target = fromIntent ?: usbManager.accessoryList?.firstOrNull {
            it.manufacturer == "DooScreen" && it.model == "ExtendedDisplay"
        }
        if (target != null && usbManager.hasPermission(target)) {
            viewModel.attachUsbAccessory(usbManager, target)
        }
    }

    private fun openUsbTetheringSettings() {
        try {
            startActivity(Intent("android.settings.TETHER_SETTINGS"))
        } catch (_: Throwable) {
            try {
                startActivity(Intent(Settings.ACTION_WIRELESS_SETTINGS))
            } catch (_: Throwable) {
            }
        }
    }

    private fun openDeveloperLink(kind: String) {
        // Strict compile-time allowlist — only opens user-clicked developer links.
        val intent = when (kind) {
            "website" -> Intent(Intent.ACTION_VIEW, Uri.parse("https://premsagarpandey.is-a.dev"))
            "email" -> Intent(Intent.ACTION_SENDTO, Uri.parse("mailto:premsagarpandeycse@gmail.com"))
            "github" -> Intent(Intent.ACTION_VIEW, Uri.parse("https://github.com/premsagarpandey"))
            "linkedin" -> Intent(Intent.ACTION_VIEW, Uri.parse("https://www.linkedin.com/in/prem-sagar-pandey-2b0022382/"))
            else -> return
        }
        try {
            startActivity(intent)
        } catch (_: Throwable) {
        }
    }

    private fun setImmersiveMode(enabled: Boolean) {
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
            val lp = window.attributes
            lp.layoutInDisplayCutoutMode = if (enabled) {
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
            } else {
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_DEFAULT
            }
            window.attributes = lp
        } else if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.P) {
            val lp = window.attributes
            lp.layoutInDisplayCutoutMode = if (enabled) {
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
            } else {
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_DEFAULT
            }
            window.attributes = lp
        }
        val controller = WindowInsetsControllerCompat(window, window.decorView)
        if (enabled) {
            controller.hide(WindowInsetsCompat.Type.systemBars())
            controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        } else {
            controller.show(WindowInsetsCompat.Type.systemBars())
        }
    }
}
