package com.hentaipark.hentai_park

import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import uniffi.park_ffi.StorageException

internal fun scheduleRecovery(context: Context, delayMillis: Long) {
    val service = ComponentName(context, UpgradeRecoveryJob::class.java)
    context.getSystemService(JobScheduler::class.java)
        .schedule(JobInfo.Builder(0x504152, service).setMinimumLatency(delayMillis).build())
}

/** 升级广播的进程可能在下次打开页面之前退出。由系统安排未完成的恢复。 */
class UpgradeReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        if (!File(context.filesDir, "park/backup_restore.json").isFile) return
        scheduleRecovery(context,0)
    }
}

class UpgradeRecoveryJob : JobService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var active: Job? = null

    override fun onStartJob(params: JobParameters): Boolean {
        active = scope.launch {
            val retry = withContext(Dispatchers.IO) {
                try {
                    openLibrary(this@UpgradeRecoveryJob).close()
                    false
                } catch (error: StorageException) {
                    error is StorageException.IoFailure || error is StorageException.PendingRecovery
                }
            }
            jobFinished(params, retry)
        }
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        active?.cancel()
        return true
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }
}
