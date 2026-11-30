# Android facade round (2026-11-28)

State file of the agent fixing the facade findings of `docs/research/review-android.md` (F1–F9, N1) and the coordinator's
findings A1 (`@JvmSynthetic`) and A2 (untyped `Task` results). Updated after each finished task.

## Task 1 (F2, cancellation) and task 2 (F1, dispatcher): done

What changed (`src/NativeBinding.Tool/Android/CoroutineFacade.cs`):
- The Task completes only from Kotlin (`Call.resumeWith`/`complete`). Canceled only when Kotlin resumes with a
  `java.util.concurrent.CancellationException` after the token was cancelled; otherwise the real result or exception.
- A token cancelled before the call, or while registering, returns a Canceled Task without starting Kotlin.
- `cts.Cancel()` only queues `Call.cancel()` (Job cancel) to a thread-pool thread: Kotlin's cancellation handlers never run
  on the thread that cancels.
- Dispatcher rule: a call made on the Android main thread runs with `Dispatchers.Main.immediate` (kotlinx-coroutines-android's
  when present, otherwise NativeBinding's own equivalent `NativeBinding.MainImmediate`); any other thread: `Dispatchers.Default`.
- Without kotlinx.coroutines: no Job, no dispatcher; a running call cannot be cancelled and the Task gets Kotlin's result.
  `Task.WaitAsync(token)` abandons instead.
- F5: any exception of the bound call (not only `Java.Lang.Throwable`) faults the Task. F6: a cancellation Kotlin reports on
  its own stays a faulted Task (documented). F7: no `[ThreadStatic]` namespace. F8: helper package segments are sanitised,
  and a javac error in the helper drops the coroutine facade instead of the binding. F9: a javac error drops exactly the
  facade method on that line.

Proof: unit tests 199/199 (13 new in `AndroidFacadeTests.cs`); `scripts/verify.sh --only android` exit 0, A: PASS, emulator
`dev.nbexp.androiddeclared` 40/40 and `dev.nbexp.mauiandroiddeclared` 35/35 (`.work/evidence/own-code-emulator-1.json`).
New checks: token cancelled before the call (Kotlin not started), non-cancellable work returns its result, Canceled only
after Kotlin's 400 ms cleanup with `Cancel()` taking 0 ms, the stdlib-only fixture `dev.nbexp.fixture:plainsuspend`
(token ignored; `WaitAsync` abandons in 58 ms), pool-thread calls resume on `DefaultDispatcher-worker-1`, UI-thread calls let
Kotlin call `TextView.setText` + `requestLayout` after a delay (resumed on `main`; the same call from a pool thread fails with
`CalledFromWrongThreadException` as a control), C# continues on the UI thread after `await`, `cts.Cancel()` on the UI thread
returns in 0 ms. The fixture's hand-written continuations now extend `kotlin.coroutines.jvm.internal.ContinuationImpl`
like kotlinc's state machines (a plain `Continuation` is never intercepted, so the first run showed `DefaultExecutor`).

## Task 5 (F4, Flow): own code done; corpus flow pending

Flows are read through `FlowKt.produceIn(buffer(flow, capacity, SUSPEND))` on `Dispatchers.Default`; default capacity 0
(the collector waits in `emit` until the loop has taken the item); `AsAsyncEnumerable(flow, bufferCapacity)` for N.
Emulator: produced 4 of 1000 while the consumer took 3 slowly; producer on `DefaultDispatcher-worker-1`; buffer 4 -> 6
produced; break stops the producer; exception after items 1,2,3; nulls; re-enumeration; UI-thread loop body on main.

## Task 3 (A1, @JvmSynthetic): done

Census counts ACC_SYNTHETIC methods that Kotlin metadata matches to a public function or property accessor (tag
`jvm-synthetic`). `SyntheticFacade.cs` generates `<Class>Synthetic` Java classes calling them with
`getDeclaredMethod`/`Method.invoke` (reasoning in `docs/design-notes.md`, "Facade round"); wrappers go onto the original
C# type; keep rules go into the binding's sidecar `.aar` as `proguard.txt` (`ProguardConfiguration`).
RevenueCat 11.5.0: members 4710 -> 5193 (483 jvm-synthetic: 37 suspend, 439 accessors, 7 functions), usable 3748 -> 4227,
4 dropped (companion members; reason says so). Coil: 910 -> 925 members, usable 818 -> 836.
Run time (`scripts/android_runtime_corpus.py --only RcAmp,RcAmpR8`, `.work/evidence/runtime-rcamp-2.log`):
`AwaitOfferingsAsync` and `AwaitCustomerInfoAsync` with a made-up key deliver `PurchasesException`
(InvalidCredentialsError, CustomerInfoError) through typed Tasks; Debug 21/21, Release with `AndroidLinkTool=r8` 21/21.
R8: the facade's rules reach R8 (`lp/126/jl/proguard.txt`), and .NET's own generated rules keep only bound members
(`awaitStorefrontCountryCode`, not `awaitOfferings`). Negative control: with our `awaitOfferings` rule removed R8 still
kept the method (R8 recognises `getDeclaredMethod` with constant arguments, and .NET passes `-dontobfuscate`), so in this
configuration the rules are defence in depth, not shown to be necessary.
Found on the way (build layer, not fixed): a binding build path over ~260 characters makes csc exit 1 without printing
its error (272 fail, 249 pass, same project); NB2001 "csc exited with code 1" results. The combo apps therefore have
short ids (`RcAmp`, `RcAmpR8`).

## Task 4 (A2/F3, typed results): done

Types from all generated types and the assemblies csc referenced (`RegisterDump.Types`); the metadata reader's trailing
`;` stripped. RevenueCat: `Task<Offerings>`, `Task<CustomerInfo>`, `Task<Java.Util.Locale>`, untyped 35 -> 4 (Kotlin
List/Map). Coil: `ExecuteAsync -> Task<IImageResult>`, `Task<Android.Graphics.Bitmap>`, untyped 1 (type parameter).
Amplitude: `Task<BaseEvent?>`, untyped 0. Emulator: Coil 4/4 with the typed result; RcAmp checks use the typed Tasks.

## Task 6 (two declarations in one plain app): done

`scripts/android_runtime_corpus.py` ids `RcAmp` (Debug) and `RcAmpR8` (Release, R8, no AOT: NETSDK1147 for the AOT
pack), checks `tests/declared/CorpusRuntime/RevenueCatAmplitude.cs` (the coordinator's 18 checks plus synthetic, typed,
non-suspend synthetic). Both 21/21.

## Task 7 (remaining review facade findings)

F5, F6 (documented, not mapped), F7, F8, F9, C4, N1 (overrides through the base wrapper; interface members say a C#
implementation still needs a Continuation): fixed, unit tests in `AndroidFacadeTests.cs`. Build message names every
facade count (`AndroidCommands.Summary`, outside my files, one hunk). O1: the Coil corpus check still cancels before the
call only; mid-flight cancellation is proven on our own fixture (not on Coil).

## Task 8 (stretch, default arguments): not done

Not started (budget). What it would take is written in `docs/design-notes.md` ("Facade round", default arguments): the
`$default` call is now reachable through the synthetic facade; the open part is the C# overload shape and its proof.

## Final run (2026-11-28, `.work/evidence/final.log`)

- Unit tests 199/199 (186 before + 13 in `AndroidFacadeTests.cs`).
- `scripts/verify.sh --only android`: exit 0, A: PASS; emulator `androiddeclared` 40/40, `mauiandroiddeclared` 35/35.
- Corpus (compile and link), before -> after: RevenueCat members 4710 -> 5193, usable 3748 -> 4227, not usable 0 -> 0;
  Amplitude 1926, usable 1830 -> 1831, not usable 1 -> 0; Coil 910 -> 925, usable 818 -> 836, not usable 3 -> 0;
  Mixpanel 551/549 unchanged; Facebook 4161/3483 unchanged. No library worse.
- Entry points (RevenueCat, Amplitude, Coil, Mixpanel; spec with the two patterns added): before 28/30, after 30/30;
  with the old spec 27/28 -> 28/28 ("offerings (suspend)" now passes, pattern untouched). Facebook 8/8 -> 8/8.
- Run time (`scripts/android_runtime_corpus.py`, default set): Mixpanel 8/8 (new: `MixpanelEventBridge.events()` Flow
  delivers a tracked event), OkHttp 6/6, Firebase 7/7, Coil 4/4, Facebook 7/7, RcAmp 21/21, RcAmpR8 21/21; emulator-5580
  gone afterwards.
