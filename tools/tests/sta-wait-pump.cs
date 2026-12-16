using System;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;

class STAWaitPumpTest
{
    const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    const uint WM_USER = 0x0400;

    const uint SEND_TEST = 1;
    const uint POST_TEST = 2;

    delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern ushort RegisterClass([In] ref WNDCLASS lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, IntPtr lpdwResult);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    class WaitTest
    {
        const String CHILD_CLASS_NAME = "child_class";
        static WndProc child_wnd_proc;

        Action<ManualResetEvent, ManualResetEvent> wait;
        String test_name;

        struct TestResult
        {
            public volatile bool in_test;
            public bool send_done;
            public bool post_done;
        }

        static unsafe WaitTest()
        {
            child_wnd_proc = (hWnd, msg, wParam, lParam) =>
            {
                if (msg == WM_USER && lParam != IntPtr.Zero)
                {
                    TestResult* result = (TestResult*)lParam;

                    if ((uint)wParam == SEND_TEST && result->in_test)
                        result->send_done = true;
                    else if ((uint)wParam == POST_TEST && result->in_test)
                        result->post_done = true;
                }
                return DefWindowProc(hWnd, msg, wParam, lParam);
            };

            var child_class = new WNDCLASS
            {
                lpfnWndProc = child_wnd_proc,
                lpszClassName = CHILD_CLASS_NAME,
            };
            RegisterClass(ref child_class);
        }

        public WaitTest(String test_name, Action<ManualResetEvent, ManualResetEvent> wait)
        {
            this.test_name = test_name;
            this.wait = wait;
        }

        unsafe public bool DoTest()
        {
            var test_ready = new ManualResetEvent(false);
            var test_done = new ManualResetEvent(false);
            IntPtr child_hwnd = IntPtr.Zero;
            var result = new TestResult();
            var success = true;

            var child_thread = new Thread(() =>
            {
                child_hwnd = CreateWindowEx(
                            0, CHILD_CLASS_NAME, "child", WS_OVERLAPPEDWINDOW,
                            0, 0, 100, 100,
                            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

                wait(test_ready, test_done);
            });
            child_thread.SetApartmentState(ApartmentState.STA);
            child_thread.Start();

            test_ready.WaitOne();

            result.in_test = true;
            PostMessage(child_hwnd, WM_USER, (IntPtr)POST_TEST, (IntPtr)(&result));
            SendMessageTimeout(child_hwnd, WM_USER, (IntPtr)SEND_TEST, (IntPtr)(&result), 0, 2000, IntPtr.Zero);
            result.in_test = false;

            test_done.Set();
            child_thread.Join();

            if (!result.send_done)
            {
                Console.WriteLine($"{test_name}: send message was never processed");
                success = false;
            }

            if (result.post_done)
            {
                Console.WriteLine($"{test_name}: post message was unexpectedly processed");
                success = false;
            }

            return success;
        }
    }

    static int Main(string[] argv)
    {
        var success = true;
        var tests = new List<WaitTest> {
            /* Test WaitOne */
            new WaitTest("WaitOne", (test_ready, test_done) => {
                test_ready.Set();
                test_done.WaitOne();
            }),
            /* Test WaitAny with one handle */
            new WaitTest("WaitAny (single handle)", (test_ready, test_done) => {
                test_ready.Set();
                WaitHandle.WaitAny(new WaitHandle[] {test_done});
            }),
            /* Test WaitAny with multiple handles */
            new WaitTest("WaitAny (multiple handle)", (test_ready, test_done) => {
                var dummy = new ManualResetEvent(false);
                test_ready.Set();
                WaitHandle.WaitAny(new WaitHandle[] {test_done, dummy});
            }),
            /* Test WaitAll with one handle (multiple handles causes an exception on Windows) */
            new WaitTest("WaitAll", (test_ready, test_done) => {
                test_ready.Set();
                WaitHandle.WaitAll(new WaitHandle[] {test_done});
            }),
            /* Test Thread.Join */
            new WaitTest("Thread.Join", (test_ready, test_done) => {
                var child_thread = new Thread(() => {
                    test_ready.Set();
                    test_done.WaitOne();
                });
                child_thread.Start();
                child_thread.Join();
            }),
            /* Test Monitor.Wait */
            new WaitTest("Monitor.Wait", (test_ready, test_done) => {
                var obj = new Object();
                var child_thread = new Thread(() => {
                    lock (obj)
                    {
                        test_ready.Set();
                        test_done.WaitOne();
                        Monitor.Pulse(obj);
                    }
                });
                lock (obj)
                {
                    child_thread.Start();
                    Monitor.Wait(obj);
                }
            }),
        };

        if (((IList<string>)argv).Contains ("Monitor.Enter"))
        {
            /* Test Monitor.Enter - not working on Mono yet */
            tests.Add (new WaitTest("Monitor.Enter", (test_ready, test_done) => {
                var obj = new Object();
                var locked = new ManualResetEvent(false);
                var child_thread = new Thread(() => {
                    lock(obj)
                    {
                        locked.Set();
                        test_done.WaitOne();
                    }
                });
                child_thread.Start();
                locked.WaitOne();
                test_ready.Set();
                lock(obj) {}
            }));
        }

        foreach (var test in tests) {
            if (!test.DoTest())
                success = false;
        }

        return success ? 0 : 1;
    }
}
