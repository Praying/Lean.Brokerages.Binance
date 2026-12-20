/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and limitations under the License.
*/

using QuantConnect.Brokerages.Binance.Enums;
using QuantConnect.Interfaces;
using QuantConnect.Securities;
using System;
using System.Runtime.CompilerServices;

namespace QuantConnect.Brokerages.Binance
{
    /// <summary>
    /// Extension methods that let an algorithm configure the Binance futures account it trades on.
    /// </summary>
    public static class BinanceFuturesAlgorithmExtensions
    {
        private static readonly ConditionalWeakTable<ISecurityProvider, PositionModeRequest> _positionModeRequests = new();

        /// <summary>
        /// Requests the position mode of the Binance futures account the algorithm trades on. The brokerage applies the request once when the live deployment starts, after <c>Initialize</c>.
        /// </summary>
        /// <param name="algorithm">The algorithm that trades on the account</param>
        /// <param name="positionMode">The position mode to set on the account</param>
        /// <exception cref="ArgumentNullException">The algorithm is null</exception>
        /// <exception cref="ArgumentOutOfRangeException">The position mode is not <see cref="BinancePositionMode.OneWay"/> or <see cref="BinancePositionMode.Hedge"/></exception>
        public static void SetPositionMode(this IAlgorithm algorithm, BinancePositionMode positionMode)
        {
            if (algorithm == null)
            {
                throw new ArgumentNullException(nameof(algorithm));
            }

            if (positionMode != BinancePositionMode.OneWay && positionMode != BinancePositionMode.Hedge)
            {
                throw new ArgumentOutOfRangeException(nameof(positionMode), positionMode,
                    $"BinanceFuturesAlgorithmExtensions.{nameof(SetPositionMode)}: The position mode has to be OneWay or Hedge.");
            }

            // a Python algorithm and the engine wrapper that runs it are different objects that share one portfolio,
            // so the portfolio identifies the algorithm across both
            _positionModeRequests.GetValue(algorithm.Portfolio, _ => new PositionModeRequest()).PositionMode = positionMode;
        }

        /// <summary>
        /// Gets the position mode the algorithm requested for the Binance futures account.
        /// </summary>
        /// <param name="algorithm">The algorithm that trades on the account</param>
        /// <returns>The position mode the algorithm requested, or null when it requested none</returns>
        internal static BinancePositionMode? GetRequestedPositionMode(IAlgorithm algorithm)
        {
            var portfolio = algorithm?.Portfolio;
            if (portfolio == null)
            {
                return null;
            }

            return _positionModeRequests.TryGetValue(portfolio, out var request) ? request.PositionMode : null;
        }

        private sealed class PositionModeRequest
        {
            public BinancePositionMode? PositionMode;
        }
    }
}
