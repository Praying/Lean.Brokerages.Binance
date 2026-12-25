/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
*/

using Moq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using QuantConnect.Algorithm;
using QuantConnect.Brokerages.Binance.Enums;
using QuantConnect.Brokerages.Binance.Extensions;
using QuantConnect.Data;
using QuantConnect.Data.Market;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Orders;
using QuantConnect.Packets;
using QuantConnect.Securities;
using QuantConnect.Util;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuantConnect.Brokerages.Binance.Tests
{
    /// <summary>
    /// Tests the leverage and the position mode that the futures brokerages apply to the exchange account.
    /// The exchange is a fake that answers on the loopback interface, so no test reaches the network.
    /// </summary>
    [TestFixture]
    public class BinanceFuturesAccountSettingsTests
    {
        private const string UsdMargined = "USD-M";
        private const string CoinMargined = "COIN-M";

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void SetLeverageSendsSignedLeverageRequest(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);

            var accepted = restClient.SetLeverage(futuresWorld.FirstSymbol, 10);

            Assert.IsTrue(accepted);
            var request = fakeApi.Requests.Single();
            Assert.AreEqual("POST", request.HttpMethod);
            Assert.AreEqual($"{futuresWorld.Prefix}/leverage", request.Path);
            Assert.AreEqual("test-key", request.ApiKey);
            StringAssert.Contains($"symbol={futuresWorld.FirstBrokerageSymbol}", request.Body);
            StringAssert.Contains("leverage=10", request.Body);

            var signedPayloadAndSignature = request.Body.Split(new[] { "&signature=" }, StringSplitOptions.None);
            Assert.AreEqual(2, signedPayloadAndSignature.Length);
            Assert.AreEqual(
                BinanceExtensions.GetAuthenticationToken("test-secret", signedPayloadAndSignature[0]),
                signedPayloadAndSignature[1]);
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void SetPositionModeSendsDualSidePosition(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);

            Assert.IsTrue(restClient.SetPositionMode(BinancePositionMode.Hedge));
            Assert.IsTrue(restClient.SetPositionMode(BinancePositionMode.OneWay));

            var positionModeRequests = RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/positionSide/dual");
            Assert.AreEqual(2, positionModeRequests.Length);
            StringAssert.Contains("dualSidePosition=true", positionModeRequests[0].Body);
            StringAssert.Contains("dualSidePosition=false", positionModeRequests[1].Body);
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void GetPositionModeReadsTheAccount(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);

            fakeApi.IsInHedgeMode = true;
            Assert.AreEqual(BinancePositionMode.Hedge, restClient.GetPositionMode());

            fakeApi.IsInHedgeMode = false;
            Assert.AreEqual(BinancePositionMode.OneWay, restClient.GetPositionMode());
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void RefusedChangeIsReportedAsError(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);
            var messages = new List<BrokerageMessageEvent>();
            restClient.Message += (sender, message) => messages.Add(message);
            fakeApi.RefuseLeverage = true;

            var accepted = restClient.SetLeverage(futuresWorld.FirstSymbol, 10);

            Assert.IsFalse(accepted);
            var message = messages.Single();
            Assert.AreEqual(BrokerageMessageType.Error, message.Type);
            StringAssert.Contains("Leverage is not valid", message.Message);
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void SubscribingPushesTheLeverageTheStrategySet(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, _, configuredSecurity, leftAloneSecurity) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                configuredSecurity.SetLeverage(10);
                leftAloneSecurity.SetLeverage(futuresWorld.BrokerageModel.GetLeverage(leftAloneSecurity));
                ConnectTheWayLeanDoes(brokerage);

                brokerage.Subscribe(CreateSubscription(futuresWorld.FirstSymbol), null);
                brokerage.Subscribe(CreateSubscription(futuresWorld.SecondSymbol), null);
                brokerage.Subscribe(CreateSubscription(futuresWorld.FirstSymbol), null);

                var leverageRequests = RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/leverage");
                Assert.AreEqual(1, leverageRequests.Length);
                StringAssert.Contains($"symbol={futuresWorld.FirstBrokerageSymbol}", leverageRequests[0].Body);
                StringAssert.Contains("leverage=10", leverageRequests[0].Body);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void PlacingAnOrderPushesAChangedLeverage(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, _, configuredSecurity, _) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                configuredSecurity.SetLeverage(10);
                ConnectTheWayLeanDoes(brokerage);
                brokerage.Subscribe(CreateSubscription(futuresWorld.FirstSymbol), null);
                configuredSecurity.SetLeverage(20);

                var submitted = brokerage.PlaceOrder(new MarketOrder(futuresWorld.FirstSymbol, 1m, DateTime.UtcNow));

                Assert.IsTrue(submitted);
                var requests = fakeApi.Requests.ToArray();
                var changedLeverageIndex = Array.FindIndex(requests, request =>
                    request.HttpMethod == "POST"
                    && request.Path == $"{futuresWorld.Prefix}/leverage"
                    && request.Body.Contains("leverage=20"));
                var orderIndex = Array.FindIndex(requests, request =>
                    request.HttpMethod == "POST"
                    && request.Path == $"{futuresWorld.Prefix}/order");
                Assert.IsTrue(changedLeverageIndex >= 0, "The changed leverage was not sent to the exchange");
                Assert.IsTrue(orderIndex >= 0, "The order was not sent to the exchange");
                Assert.Less(changedLeverageIndex, orderIndex);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void RefusedLeverageIsTriedAgainWhenTheSymbolIsUsedAgain(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, _, configuredSecurity, _) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                configuredSecurity.SetLeverage(10);
                fakeApi.RefuseLeverage = true;
                ConnectTheWayLeanDoes(brokerage);

                brokerage.Subscribe(CreateSubscription(futuresWorld.FirstSymbol), null);
                Assert.AreEqual(1, RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/leverage").Length);

                fakeApi.RefuseLeverage = false;
                brokerage.Subscribe(CreateSubscription(futuresWorld.FirstSymbol), null);
                Assert.AreEqual(2, RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/leverage").Length);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void ConnectingAppliesThePositionModeFromBrokerageData(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var job = CreateJobRequesting(BinancePositionMode.Hedge);
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, job);
            using (brokerage)
            {
                ConnectTheWayLeanDoes(brokerage);

                var positionModeRequests = RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(2, positionModeRequests.Length);
                Assert.AreEqual("GET", positionModeRequests[0].HttpMethod);
                Assert.AreEqual("POST", positionModeRequests[1].HttpMethod);
                StringAssert.Contains("dualSidePosition=true", positionModeRequests[1].Body);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void MatchingPositionModeIsNotPosted(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi { IsInHedgeMode = true };
            var job = CreateJobRequesting(BinancePositionMode.Hedge);
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, job);
            using (brokerage)
            {
                ConnectTheWayLeanDoes(brokerage);

                var positionModeRequests = RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(1, positionModeRequests.Length);
                Assert.AreEqual("GET", positionModeRequests[0].HttpMethod);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void MissingPositionModeLeavesTheAccountAlone(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                ConnectTheWayLeanDoes(brokerage);

                Assert.AreEqual(0, RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual").Length);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void UnknownPositionModeFailsTheConnection(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var job = new LiveNodePacket();
            job.BrokerageData[BinanceFuturesBrokerageFactory.PositionModeKeyName] = "Both";
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, job);
            using (brokerage)
            {
                Assert.Throws<ArgumentException>(() => ConnectTheWayLeanDoes(brokerage));
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void SetPositionModeAndSetLeverageReachTheExchange(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                dynamic futuresBrokerage = brokerage;
                ConnectTheWayLeanDoes(brokerage);

                Assert.IsTrue((bool)futuresBrokerage.SetPositionMode(BinancePositionMode.Hedge));
                var positionModeRequests = RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(1, positionModeRequests.Length);
                StringAssert.Contains("dualSidePosition=true", positionModeRequests[0].Body);

                Assert.IsTrue((bool)futuresBrokerage.SetLeverage(futuresWorld.FirstSymbol, 5));
                var leverageRequests = RequestsTo(fakeApi, "POST", $"{futuresWorld.Prefix}/leverage");
                Assert.AreEqual(1, leverageRequests.Length);
                StringAssert.Contains("leverage=5", leverageRequests[0].Body);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void StrategyRequestedPositionModeIsAppliedWhenConnecting(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var (brokerage, algorithm, _, _) = CreateBrokerage(futuresWorld, fakeApi, new LiveNodePacket());
            using (brokerage)
            {
                BinanceFuturesAlgorithmExtensions.SetPositionMode(algorithm, BinancePositionMode.Hedge);
                ConnectTheWayLeanDoes(brokerage);

                var positionModeRequests = RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(2, positionModeRequests.Length);
                Assert.AreEqual("GET", positionModeRequests[0].HttpMethod);
                Assert.AreEqual("POST", positionModeRequests[1].HttpMethod);
                StringAssert.Contains("dualSidePosition=true", positionModeRequests[1].Body);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void StrategyRequestedPositionModeWinsOverBrokerageData(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            var job = CreateJobRequesting(BinancePositionMode.OneWay);
            var (brokerage, algorithm, _, _) = CreateBrokerage(futuresWorld, fakeApi, job);
            using (brokerage)
            {
                BinanceFuturesAlgorithmExtensions.SetPositionMode(algorithm, BinancePositionMode.Hedge);
                ConnectTheWayLeanDoes(brokerage);

                var positionModeRequests = RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(2, positionModeRequests.Length);
                Assert.AreEqual("GET", positionModeRequests[0].HttpMethod);
                Assert.AreEqual("POST", positionModeRequests[1].HttpMethod);
                StringAssert.Contains("dualSidePosition=true", positionModeRequests[1].Body);
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void SetPositionModeRejectsUnknownMode(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);

            Assert.Throws<ArgumentOutOfRangeException>(() => restClient.SetPositionMode((BinancePositionMode)int.MaxValue));
            Assert.AreEqual(0, fakeApi.Requests.Count);
        }

        [Test]
        public void SetPositionModeExtensionValidatesItsArguments()
        {
            Assert.Throws<ArgumentNullException>(() => BinanceFuturesAlgorithmExtensions.SetPositionMode(null, BinancePositionMode.Hedge));

            var algorithm = new QCAlgorithm();
            Assert.Throws<ArgumentOutOfRangeException>(() => BinanceFuturesAlgorithmExtensions.SetPositionMode(algorithm, (BinancePositionMode)(-1)));
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void MalformedPositionModeResponseIsReportedAsError(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi();
            using var rateGate = new RateGate(300, TimeSpan.FromSeconds(10));
            using var restClient = CreateRestClient(futuresWorld, fakeApi, rateGate);
            var messages = new List<BrokerageMessageEvent>();
            restClient.Message += (sender, message) => messages.Add(message);

            foreach (var malformedResponse in new[] { "not-json", "{\"dualSidePosition\":\"true\"}", "{}" })
            {
                fakeApi.MalformedPositionModeResponse = malformedResponse;

                Assert.IsNull(restClient.GetPositionMode());

                var message = messages.Single();
                Assert.AreEqual(BrokerageMessageType.Error, message.Type);
                StringAssert.Contains("dualSidePosition", message.Message);
                messages.Clear();
            }
        }

        [TestCase(UsdMargined)]
        [TestCase(CoinMargined)]
        public void RefusedPositionModeIsReportedAsErrorWhileConnecting(string futuresWorldName)
        {
            var futuresWorld = CreateFuturesWorld(futuresWorldName);
            using var fakeApi = new FakeBinanceFuturesApi { RefusePositionMode = true };
            var job = CreateJobRequesting(BinancePositionMode.Hedge);
            var (brokerage, _, _, _) = CreateBrokerage(futuresWorld, fakeApi, job);
            using (brokerage)
            {
                var messages = new List<BrokerageMessageEvent>();
                brokerage.Message += (sender, message) => messages.Add(message);

                ConnectTheWayLeanDoes(brokerage);

                var positionModeRequests = RequestsTo(fakeApi, null, $"{futuresWorld.Prefix}/positionSide/dual");
                Assert.AreEqual(2, positionModeRequests.Length);
                Assert.AreEqual("GET", positionModeRequests[0].HttpMethod);
                Assert.AreEqual("POST", positionModeRequests[1].HttpMethod);

                Assert.IsTrue(
                    messages.Any(message => message.Type == BrokerageMessageType.Error && message.Message.Contains("positionSide/dual")),
                    "The refused position mode was not reported as an error");
            }
        }

        private static FuturesWorld CreateFuturesWorld(string name)
        {
            return name == UsdMargined
                ? new FuturesWorld(
                    typeof(BinanceFuturesRestApiClient),
                    typeof(BinanceFuturesBrokerage),
                    new BinanceFuturesBrokerageModel(AccountType.Margin),
                    "/fapi/v1",
                    "XRPUSDT",
                    "XRPUSDT",
                    "ETHUSDT")
                : new FuturesWorld(
                    typeof(BinanceCoinFuturesRestApiClient),
                    typeof(BinanceCoinFuturesBrokerage),
                    new BinanceCoinFuturesBrokerageModel(AccountType.Margin),
                    "/dapi/v1",
                    "BTCUSD",
                    "BTCUSD_PERP",
                    "ETHUSD");
        }

        private static LiveNodePacket CreateJobRequesting(BinancePositionMode positionMode)
        {
            var job = new LiveNodePacket();
            job.BrokerageData[BinanceFuturesBrokerageFactory.PositionModeKeyName] = positionMode.ToString();
            return job;
        }

        private static BinanceFuturesRestApiClient CreateRestClient(FuturesWorld futuresWorld, FakeBinanceFuturesApi fakeApi, RateGate rateGate)
        {
            return (BinanceFuturesRestApiClient)Activator.CreateInstance(
                futuresWorld.RestClientType,
                new SymbolPropertiesDatabaseSymbolMapper(Market.Binance),
                new Mock<ISecurityProvider>().Object,
                "test-key",
                "test-secret",
                fakeApi.BaseUrl,
                rateGate);
        }

        private static (BinanceBrokerage Brokerage, QCAlgorithm Algorithm, Security FirstSecurity, Security SecondSecurity) CreateBrokerage(
            FuturesWorld futuresWorld,
            FakeBinanceFuturesApi fakeApi,
            LiveNodePacket job)
        {
            var securities = new SecurityManager(new TimeKeeper(DateTime.UtcNow, TimeZones.NewYork))
            {
                { futuresWorld.FirstSymbol, BinanceBrokerageTests.CreateSecurity(futuresWorld.FirstSymbol) },
                { futuresWorld.SecondSymbol, BinanceBrokerageTests.CreateSecurity(futuresWorld.SecondSymbol) }
            };
            var algorithm = new QCAlgorithm();
            algorithm.SetBrokerageModel(futuresWorld.BrokerageModel);
            algorithm.Securities = securities;
            var transactions = new SecurityTransactionManager(algorithm, securities);
            algorithm.Transactions = transactions;
            algorithm.Portfolio = new SecurityPortfolioManager(securities, transactions, new AlgorithmSettings());

            var brokerage = (BinanceBrokerage)Activator.CreateInstance(
                futuresWorld.BrokerageType,
                "test-key",
                "test-secret",
                fakeApi.BaseUrl,
                fakeApi.WebSocketUrl,
                algorithm,
                new AggregationManager(),
                job);

            return (brokerage, algorithm, securities[futuresWorld.FirstSymbol], securities[futuresWorld.SecondSymbol]);
        }

        /// <summary>
        /// Connects the brokerage the way Lean does while it sets up a deployment. The public Connect() returns at once,
        /// because the brokerage reports itself connected as long as it has no REST client. The first call that reads the
        /// account creates the client, and that is when the brokerage applies the brokerage data.
        /// </summary>
        private static void ConnectTheWayLeanDoes(BinanceBrokerage brokerage)
        {
            brokerage.Connect();
            brokerage.GetCashBalance();
        }

        private static SubscriptionDataConfig CreateSubscription(Symbol symbol)
        {
            return new SubscriptionDataConfig(
                typeof(TradeBar),
                symbol,
                Resolution.Minute,
                TimeZones.Utc,
                TimeZones.Utc,
                fillForward: false,
                extendedHours: false,
                isInternalFeed: false,
                isCustom: false,
                tickType: TickType.Trade);
        }

        /// <summary>
        /// The requests that reached the exchange for the path and, unless it is null, the method.
        /// </summary>
        private static RecordedRequest[] RequestsTo(FakeBinanceFuturesApi fakeApi, string httpMethod, string path)
        {
            return fakeApi.Requests
                .Where(request => request.Path == path && (httpMethod == null || request.HttpMethod == httpMethod))
                .ToArray();
        }

        private sealed record FuturesWorld(
            Type RestClientType,
            Type BrokerageType,
            IBrokerageModel BrokerageModel,
            string Prefix,
            string FirstTicker,
            string FirstBrokerageSymbol,
            string SecondTicker)
        {
            public Symbol FirstSymbol => Symbol.Create(FirstTicker, SecurityType.CryptoFuture, Market.Binance);

            public Symbol SecondSymbol => Symbol.Create(SecondTicker, SecurityType.CryptoFuture, Market.Binance);
        }

        private sealed record RecordedRequest(string HttpMethod, string Path, string Body, string ApiKey);

        /// <summary>
        /// A Binance futures exchange that answers on the loopback interface. It records every REST request,
        /// answers the account, listen key, position mode, leverage and order endpoints of both futures worlds,
        /// and accepts every websocket without talking on it.
        /// </summary>
        private sealed class FakeBinanceFuturesApi : IDisposable
        {
            private readonly HttpListener _listener = new();
            private readonly ConcurrentQueue<RecordedRequest> _requests = new();
            private readonly ConcurrentBag<WebSocket> _webSockets = new();

            /// <summary>
            /// The position mode the account is in.
            /// </summary>
            public volatile bool IsInHedgeMode;

            /// <summary>
            /// Makes the exchange refuse every change of leverage.
            /// </summary>
            public volatile bool RefuseLeverage;

            /// <summary>
            /// Makes the exchange refuse every change of position mode.
            /// </summary>
            public volatile bool RefusePositionMode;

            /// <summary>
            /// When set, the exchange answers the position mode with this content instead of a boolean dualSidePosition.
            /// </summary>
            public volatile string MalformedPositionModeResponse;

            public string BaseUrl { get; }

            public string WebSocketUrl { get; }

            public ConcurrentQueue<RecordedRequest> Requests => _requests;

            public FakeBinanceFuturesApi()
            {
                var port = FindFreePort();
                BaseUrl = $"http://127.0.0.1:{port}";
                WebSocketUrl = $"ws://127.0.0.1:{port}";
                _listener.Prefixes.Add($"{BaseUrl}/");
                _listener.Start();
                _ = Task.Run(AcceptRequestsAsync);
            }

            private static int FindFreePort()
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                return port;
            }

            private async Task AcceptRequestsAsync()
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _listener.GetContextAsync();
                    }
                    catch (Exception exception) when (!_listener.IsListening && exception is HttpListenerException or ObjectDisposedException)
                    {
                        return;
                    }

                    // every request is answered on its own task, so an open websocket never delays a REST answer
                    _ = Task.Run(() => AnswerAsync(context));
                }
            }

            private async Task AnswerAsync(HttpListenerContext context)
            {
                try
                {
                    if (context.Request.IsWebSocketRequest)
                    {
                        var webSocketContext = await context.AcceptWebSocketAsync(null);
                        _webSockets.Add(webSocketContext.WebSocket);
                        return;
                    }

                    var request = new RecordedRequest(
                        context.Request.HttpMethod,
                        context.Request.Url.AbsolutePath,
                        ReadBody(context.Request),
                        context.Request.Headers["X-MBX-APIKEY"]);
                    _requests.Enqueue(request);

                    var (statusCode, content) = Answer(request);
                    var contentBytes = Encoding.UTF8.GetBytes(content);
                    context.Response.StatusCode = statusCode;
                    context.Response.ContentType = "application/json";
                    context.Response.ContentEncoding = Encoding.UTF8;
                    context.Response.ContentLength64 = contentBytes.Length;
                    await context.Response.OutputStream.WriteAsync(contentBytes);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or IOException or ObjectDisposedException)
                {
                    // the client gave up waiting for the answer
                }
            }

            private (int StatusCode, string Content) Answer(RecordedRequest request)
            {
                switch (request)
                {
                    case { HttpMethod: "POST", Path: "/fapi/v1/listenKey" or "/dapi/v1/listenKey" }:
                        return (200, "{\"listenKey\":\"fake-listen-key\"}");

                    case { HttpMethod: "GET", Path: "/fapi/v2/account" or "/dapi/v1/account" }:
                        return (200, "{\"assets\":[]}");

                    case { HttpMethod: "GET", Path: "/fapi/v1/positionSide/dual" or "/dapi/v1/positionSide/dual" }:
                        return (200, MalformedPositionModeResponse ?? $"{{\"dualSidePosition\":{(IsInHedgeMode ? "true" : "false")}}}");

                    case { HttpMethod: "POST", Path: "/fapi/v1/positionSide/dual" or "/dapi/v1/positionSide/dual" } when RefusePositionMode:
                        return (400, "{\"code\":-4059,\"msg\":\"No need to change position side.\"}");

                    case { HttpMethod: "POST", Path: "/fapi/v1/positionSide/dual" or "/dapi/v1/positionSide/dual" }:
                        IsInHedgeMode = GetFormField(request.Body, "dualSidePosition") == "true";
                        return (200, "{\"code\":200,\"msg\":\"success\"}");

                    case { HttpMethod: "POST", Path: "/fapi/v1/leverage" or "/dapi/v1/leverage" } when RefuseLeverage:
                        return (400, "{\"code\":-4028,\"msg\":\"Leverage is not valid\"}");

                    case { HttpMethod: "POST", Path: "/fapi/v1/leverage" or "/dapi/v1/leverage" }:
                        return (200, $"{{\"leverage\":{GetFormField(request.Body, "leverage")},\"maxNotionalValue\":\"1000000\",\"symbol\":\"{GetFormField(request.Body, "symbol")}\"}}");

                    case { HttpMethod: "POST", Path: "/fapi/v1/order" or "/dapi/v1/order" }:
                        return (200, $"{{\"symbol\":\"{GetFormField(request.Body, "symbol")}\",\"orderId\":1,\"status\":\"NEW\",\"type\":\"MARKET\",\"side\":\"BUY\"}}");

                    default:
                        return (404, "{\"code\":-1,\"msg\":\"Unknown endpoint\"}");
                }
            }

            private static string ReadBody(HttpListenerRequest request)
            {
                if (!request.HasEntityBody)
                {
                    return string.Empty;
                }

                using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
                return reader.ReadToEnd();
            }

            private static string GetFormField(string body, string name)
            {
                return body
                    .Split('&')
                    .Select(field => field.Split('=', 2))
                    .Where(nameAndValue => nameAndValue[0] == name)
                    .Select(nameAndValue => nameAndValue.Length > 1 ? nameAndValue[1] : string.Empty)
                    .SingleOrDefault();
            }

            public void Dispose()
            {
                foreach (var webSocket in _webSockets)
                {
                    CloseWebSocket(webSocket);
                }

                _listener.Stop();
                _listener.Close();
            }

            private static void CloseWebSocket(WebSocket webSocket)
            {
                try
                {
                    webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    // the client closed the websocket already
                }
                finally
                {
                    webSocket.Dispose();
                }
            }
        }
    }
}
