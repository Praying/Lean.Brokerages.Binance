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

using QuantConnect.Brokerages.Binance.Enums;
using QuantConnect.Interfaces;
using QuantConnect.Securities;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace QuantConnect.Brokerages.Binance
{
    /// <summary>
    /// The settings of a futures account on the exchange: the position mode the algorithm or the deployment requested
    /// and the leverage the algorithm set for each symbol.
    /// </summary>
    internal sealed class BinanceFuturesAccountSettings
    {
        private readonly BinanceFuturesRestApiClient _apiClient;
        private readonly IAlgorithm _algorithm;
        private readonly ISecurityProvider _securities;
        private readonly IBrokerageModel _brokerageModel;
        private readonly ConcurrentDictionary<Symbol, int> _appliedLeverageBySymbol = new();

        /// <summary>
        /// Creates the settings of the account that the client talks to.
        /// </summary>
        /// <param name="apiClient">The client of the futures account</param>
        /// <param name="algorithm">The algorithm that trades on the account, which carries the leverage and the position mode the algorithm requested</param>
        public BinanceFuturesAccountSettings(BinanceFuturesRestApiClient apiClient, IAlgorithm algorithm)
        {
            _apiClient = apiClient;
            _algorithm = algorithm;
            _securities = algorithm.Portfolio;
            _brokerageModel = algorithm.BrokerageModel;
        }

        /// <summary>
        /// Applies the position mode the algorithm requested or the deployment requested through the brokerage data. Leaves the account alone when neither requested one.
        /// </summary>
        /// <param name="brokerageData">The brokerage data of the live job</param>
        public void ApplyPositionMode(IReadOnlyDictionary<string, string> brokerageData)
        {
            BinancePositionMode? configuredMode = null;
            if (brokerageData != null
                && brokerageData.TryGetValue(BinanceFuturesBrokerageFactory.PositionModeKeyName, out var requestedMode)
                && !string.IsNullOrWhiteSpace(requestedMode))
            {
                configuredMode = ParsePositionMode(requestedMode);
            }

            // the algorithm request wins over the deployment setting, which is still validated when present
            var positionMode = BinanceFuturesAlgorithmExtensions.GetRequestedPositionMode(_algorithm) ?? configuredMode;
            if (positionMode != null)
            {
                SetPositionMode(positionMode.Value);
            }
        }

        /// <summary>
        /// Parses the position mode of the brokerage data, which accepts only the exact names of the modes.
        /// </summary>
        /// <param name="requestedMode">The value of the brokerage data setting</param>
        /// <returns>The position mode the value names</returns>
        private static BinancePositionMode ParsePositionMode(string requestedMode)
        {
            var trimmedMode = requestedMode.Trim();
            if (trimmedMode.Equals(nameof(BinancePositionMode.OneWay), StringComparison.OrdinalIgnoreCase))
            {
                return BinancePositionMode.OneWay;
            }

            if (trimmedMode.Equals(nameof(BinancePositionMode.Hedge), StringComparison.OrdinalIgnoreCase))
            {
                return BinancePositionMode.Hedge;
            }

            throw new ArgumentException(
                $"BinanceBrokerage: The brokerage data setting '{BinanceFuturesBrokerageFactory.PositionModeKeyName}' has the value '{requestedMode}', but only 'OneWay' and 'Hedge' are accepted.",
                BinanceFuturesBrokerageFactory.PositionModeKeyName);
        }

        /// <summary>
        /// Pushes the leverage the algorithm set for the symbol to the exchange, once per value. The base brokerage calls it when the symbol is subscribed and before each order for it.
        /// </summary>
        /// <param name="symbol">The symbol that is about to be subscribed or traded</param>
        public void ApplyLeverage(Symbol symbol)
        {
            var leverage = GetExplicitLeverage(_securities.GetSecurity(symbol), _brokerageModel);
            if (leverage == null || _appliedLeverageBySymbol.TryGetValue(symbol, out var appliedLeverage) && appliedLeverage == leverage.Value)
            {
                return;
            }

            SetLeverage(symbol, leverage.Value);
        }

        /// <summary>
        /// Changes the initial leverage of the symbol on the exchange.
        /// </summary>
        /// <returns>True if the exchange accepted the leverage, false if it refused it</returns>
        public bool SetLeverage(Symbol symbol, int leverage)
        {
            if (!_apiClient.SetLeverage(symbol, leverage))
            {
                // a refused leverage is not remembered, so it is asked for again the next time the symbol is used
                return false;
            }

            _appliedLeverageBySymbol[symbol] = leverage;
            return true;
        }

        /// <summary>
        /// Changes the position mode of the account.
        /// </summary>
        /// <returns>True if the account has the position mode after the call, false if the exchange did not answer or refused the change</returns>
        public bool SetPositionMode(BinancePositionMode positionMode)
        {
            // the exchange refuses the change when the account already has the position mode or while a position or an open order exists
            var currentMode = _apiClient.GetPositionMode();
            if (currentMode == null)
            {
                return false;
            }

            return currentMode == positionMode || _apiClient.SetPositionMode(positionMode);
        }

        /// <summary>
        /// The leverage the algorithm set for the security, or null when it kept the leverage of the brokerage model. The exchange is left alone for the symbols the algorithm did not configure.
        /// </summary>
        /// <param name="security">The security that carries the leverage</param>
        /// <param name="brokerageModel">The brokerage model, which defines the default leverage</param>
        internal static int? GetExplicitLeverage(Security security, IBrokerageModel brokerageModel)
        {
            if (security == null)
            {
                return null;
            }

            // the exchange is left alone when the security keeps the leverage of the brokerage model
            if (security.Leverage == brokerageModel.GetLeverage(security))
            {
                return null;
            }

            // the exchange takes whole leverage factors only
            return (int)Math.Round(security.Leverage);
        }
    }
}
