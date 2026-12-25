package dev.mishakov.pockethub.sync.transport

import dev.mishakov.pockethub.sync.*
import java.io.File
import java.time.LocalDate
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [33])
class TerminalHistoryWirePairTest {
    @Test fun activeV3NativeWindowsTerminalWireAndEpochCoverage() {
        val root = File(requireNotNull(System.getenv("TERMINAL_WIRE_PAIR")))
        val space = "11111111-1111-4111-8111-111111111111"
        fun read(folder: String): ReminderSnapshot {
            val file = requireNotNull(File(root,folder).listFiles()).single { SnapshotKey.allows(it.name) }
            return ReminderSnapshot.decode(space,file.name,file.readText())
        }
        val input=read("input")
        val pc=read("pc-compacted")
        val gate=requireNotNull(input.gate)
        assertEquals("active",gate.phase)
        val today=LocalDate.of(2020,2,1)
        val result=compactReminderRecords(input.records,today)
        assertEquals(8,result.size)
        assertEquals(pc.records.toSet(),result.toSet())
        fun row(author: String)=input.records.single { it.revision.deviceId==author }
        assertTrue(equivalentTerminalHistoryCovered(row("old-author"),result,today))
        assertFalse(equivalentTerminalHistoryCovered(row("base-author"),listOf(row("win-author")),today))
        assertFalse(equivalentTerminalHistoryCovered(row("state-author"),listOf(row("win-author")),today))
        assertTrue(equivalentTerminalHistoryCovered(row("epoch-old"),listOf(row("epoch-equal")),today))
        assertFalse(equivalentTerminalHistoryCovered(row("epoch-old"),listOf(row("epoch-other")),today))
        assertTrue(result.none { it.revision.deviceId in setOf("old-author","earlier-author") })
        val seen=result.groupBy { it.revision.deviceId }.mapValues { it.value.maxOf { r -> r.revision.counter } }
        val snapshot=ReminderSnapshot(space,"phone-terminal-pair",3,result,seen,gate)
        val bytes=snapshot.encode()
        val out=File(root,"reply")
        require(out.isDirectory || out.mkdirs())
        val name=snapshot.key(bytes).name
        assertEquals(snapshot,ReminderSnapshot.decode(space,name,bytes))
        File(out,name).writeText(bytes)
        println("PASS exact Android native codec accepted Windows active v3 legacy + schema2 actions, preserved bounded terminal history, returned exact payloads")
    }
}
